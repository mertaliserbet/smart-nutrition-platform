using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.FoodItems;

namespace SmartNutrition.Api.Tests;

public sealed class FoodCatalogRollbackTests
{
    private const string PreviousMigration = "20261128214322_AddLabDocumentSecurity";
    private const string CatalogMigration = "20261130061355_AddFoodCatalog";

    [PostgresFact]
    public async Task RollbackWaitsForAnAlreadyCheckedImportThenRefusesItsCommittedRows()
    {
        var gate = new BeforeImportWrite();
        await using var factory = await RegistrationApiFactory.CreateAsync(interceptor: gate);
        await using var scope = factory.Services.CreateAsyncScope();
        var importer = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var rollback = factory.Database();
        await using var observer = new NpgsqlConnection(rollback.Database.GetConnectionString());
        await observer.OpenAsync(); var relation = await FoodTableOid(observer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        // This is the CLI's migration precondition. The race starts after it has passed.
        Assert.Empty(await importer.Database.GetPendingMigrationsAsync(timeout.Token));
        gate.Armed = true;
        var importTask = new FoodCatalogImporter(importer).ImportAsync(timeout.Token);
        Task downTask = Task.CompletedTask;
        try
        {
            await Entered(gate.Entered.Task, importTask, timeout.Token);
            // The importer has read the empty parent table and retains its ACCESS SHARE
            // lock. Pause before INSERT, when the old emptiness check could still pass.
            downTask = rollback.GetService<IMigrator>().MigrateAsync(PreviousMigration, timeout.Token);
            await WaitingLock(observer, relation, "AccessExclusiveLock", downTask, timeout.Token);
            gate.Release.TrySetResult();
            var result = await importTask;
            var bundled = ProjectFoodCatalog.ReadBundled();
            Assert.Equal(bundled.Count, result.Created); Assert.Equal(bundled.Sum(x => x.Portions.Count), result.PortionsCreated);
            var error = await Assert.ThrowsAsync<PostgresException>(() => downTask);
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            await using var check = factory.Database();
            Assert.Equal(bundled.Count, await check.FoodItems.CountAsync()); Assert.Equal(bundled.Sum(x => x.Portions.Count), await check.FoodItemPortions.CountAsync());
            Assert.Contains(CatalogMigration, await check.Database.GetAppliedMigrationsAsync());
        }
        finally
        {
            gate.Release.TrySetResult(); await Settle(timeout, importTask, downTask);
        }
    }

    [PostgresFact]
    public async Task RollbackHoldingTheParentLockStopsAnAlreadyCheckedImportWithoutPartialWrites()
    {
        var gate = new AfterRollbackLock();
        await using var factory = await RegistrationApiFactory.CreateAsync(interceptor: gate);
        await using var scope = factory.Services.CreateAsyncScope();
        var rollback = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var importer = factory.Database();
        await using var observer = new NpgsqlConnection(importer.Database.GetConnectionString());
        await observer.OpenAsync(); var relation = await FoodTableOid(observer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Empty(await importer.Database.GetPendingMigrationsAsync(timeout.Token));
        gate.Armed = true;
        var downTask = rollback.GetService<IMigrator>().MigrateAsync(PreviousMigration, timeout.Token);
        Task<FoodCatalogImportResult>? importTask = null;
        try
        {
            await Entered(gate.Entered.Task, downTask, timeout.Token);
            // LOCK and the empty check have completed, but DROP has not run yet.
            importTask = new FoodCatalogImporter(importer).ImportAsync(timeout.Token);
            await WaitingLock(observer, relation, "AccessShareLock", importTask, timeout.Token);
            gate.Release.TrySetResult(); await downTask;
            var error = await Assert.ThrowsAsync<PostgresException>(() => importTask);
            Assert.Equal(PostgresErrorCodes.UndefinedTable, error.SqlState);
            await using var check = factory.Database();
            Assert.DoesNotContain(CatalogMigration, await check.Database.GetAppliedMigrationsAsync());
            await using var command = observer.CreateCommand();
            command.CommandText = "SELECT count(*) FROM information_schema.tables WHERE table_schema=current_schema() AND table_name IN ('food_items','food_item_portions')";
            Assert.Equal(0L, await command.ExecuteScalarAsync());
        }
        finally
        {
            gate.Release.TrySetResult(); await Settle(timeout, downTask, importTask ?? Task.CompletedTask);
        }
    }

    private static async Task<long> FoodTableOid(NpgsqlConnection observer)
    {
        await using var command = observer.CreateCommand(); command.CommandText = "SELECT 'food_items'::regclass::oid::bigint";
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task Entered(Task entered, Task operation, CancellationToken token)
    {
        await Task.WhenAny(entered, operation).WaitAsync(token);
        if (!entered.IsCompleted) await operation;
        Assert.True(entered.IsCompleted, "The database operation completed before reaching the expected race boundary.");
    }

    private static async Task WaitingLock(NpgsqlConnection observer, long relation, string mode, Task operation, CancellationToken token)
    {
        await using var command = observer.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_locks WHERE relation::bigint=@relation AND mode=@mode AND NOT granted)";
        command.Parameters.AddWithValue("relation", relation); command.Parameters.AddWithValue("mode", mode);
        while (true)
        {
            if (operation.IsCompleted)
            {
                await operation;
                Assert.Fail("The competing operation completed without waiting for the expected table lock.");
            }
            if ((bool)(await command.ExecuteScalarAsync(token))!) return;
            await Task.Delay(20, token);
        }
    }

    private static async Task Settle(CancellationTokenSource timeout, params Task[] tasks)
    {
        await timeout.CancelAsync();
        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { /* Observe expected competing-operation failures without hiding the assertion. */ }
    }

    private sealed class BeforeImportWrite : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _paused;
        private async Task Pause(DbCommand command, CancellationToken token)
        {
            if (Armed && command.CommandText.Contains("INSERT INTO food_items", StringComparison.Ordinal) && Interlocked.Exchange(ref _paused, 1) == 0)
            { Entered.TrySetResult(); await Release.Task.WaitAsync(token); }
        }
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { await Pause(command, cancellationToken); return result; }
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { await Pause(command, cancellationToken); return result; }
    }

    private sealed class AfterRollbackLock : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("LOCK TABLE food_items, food_item_portions IN ACCESS EXCLUSIVE MODE", StringComparison.Ordinal))
            { Entered.TrySetResult(); await Release.Task.WaitAsync(cancellationToken); }
            return result;
        }
    }
}
