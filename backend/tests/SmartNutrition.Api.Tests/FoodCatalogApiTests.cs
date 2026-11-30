using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed class FoodCatalogApiTests
{
    private const string Root = "/api/v1/food-items";

    [PostgresFact]
    public async Task ConcurrentAndRepeatedImportsKeep397StableIdsAnd281Portions()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync();
        await using var first = factory.Database(); await using var second = factory.Database();
        var results = await Task.WhenAll(new FoodCatalogImporter(first).ImportAsync(), new FoodCatalogImporter(second).ImportAsync());
        Assert.Equal(397, results.Sum(x => x.Created)); Assert.Equal(397, results.Sum(x => x.Unchanged));
        var ids = await first.FoodItems.AsNoTracking().OrderBy(x => x.SourceFoodId).Select(x => x.Id).ToArrayAsync();
        var repeat = await new FoodCatalogImporter(first).ImportAsync(); Assert.Equal(0, repeat.Created); Assert.Equal(397, repeat.Unchanged);
        Assert.Equal(101, repeat.NullNutrientValues); Assert.Equal(281, await first.FoodItemPortions.CountAsync());
        Assert.Equal(ids, await first.FoodItems.AsNoTracking().OrderBy(x => x.SourceFoodId).Select(x => x.Id).ToArrayAsync());
        Assert.False(first.Database.HasPendingModelChanges());
    }

    [PostgresFact]
    public async Task EveryPersistedNutrientAndPortionMatchesTheBundledSourceIncludingNulls()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        // Decode the source independently of UsdaCatalogSource.Read so the expected values
        // cannot share an accidental field assignment with the importer under test.
        using var stream = typeof(FoodItem).Assembly.GetManifestResourceStream(UsdaCatalogSource.ResourceName)!;
        using var source = await JsonDocument.ParseAsync(stream);
        var foods = source.RootElement.GetProperty("foods").EnumerateArray().ToArray();
        await using var db = factory.Database();
        var saved = await db.FoodItems.AsNoTracking().Include(x => x.Portions).ToListAsync();
        var bySource = saved.ToDictionary(x => (x.SourceDataType, x.SourceVersion, x.SourceFoodId));
        Assert.Equal(397, foods.Length); Assert.Equal(397, saved.Count);
        var compared = 0; var nulls = 0; var portions = 0; var negatives = 0;
        foreach (var food in foods)
        {
            var provenance = food.GetProperty("source");
            var key = (provenance.GetProperty("dataType").GetString()!, provenance.GetProperty("releaseDate").GetString()!, food.GetProperty("fdcId").ToString());
            Assert.True(bySource.TryGetValue(key, out var row)); Assert.Equal(100m, row.ServingBasisGrams);
            var expected = food.GetProperty("per100g");
            foreach (var pair in new (string Key, decimal? Actual)[] { ("energyKcal", row.CaloriesKcal), ("proteinGrams", row.ProteinGrams), ("carbsGrams", row.CarbsGrams), ("fatGrams", row.FatGrams) })
            {
                var value = expected.GetProperty(pair.Key);
                decimal? number = value.ValueKind == JsonValueKind.Null ? null : value.GetDecimal();
                Assert.Equal(number, pair.Actual); compared++; if (number is null) nulls++;
            }
            var sourcePortions = food.GetProperty("portions").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!);
            Assert.Equal(sourcePortions.Count, row.Portions.Count);
            foreach (var portion in row.Portions)
            {
                Assert.True(sourcePortions.TryGetValue(portion.SourcePortionId, out var original));
                var proof = original.GetProperty("source").GetProperty("foodPortion");
                Assert.Equal(original.GetProperty("sourceAmount").GetDecimal(), portion.SourceAmount);
                Assert.Equal(original.GetProperty("gramWeight").GetDecimal(), portion.GramWeight);
                Assert.Equal(proof.GetProperty("amount").GetDecimal(), portion.SourceAmount);
                Assert.Equal(proof.GetProperty("gramWeight").GetDecimal(), portion.GramWeight); portions++;
            }
            using var mapping = JsonDocument.Parse(row.NutrientMappingJson);
            var sourceCarbs = food.GetProperty("nutrientMapping").GetProperty("carbsGrams");
            if (sourceCarbs.ValueKind == JsonValueKind.Object && sourceCarbs.GetProperty("sourceAmount").GetDecimal() < 0)
            {
                Assert.Null(row.CarbsGrams); negatives++;
                Assert.Equal(sourceCarbs.GetProperty("sourceAmount").GetDecimal(), mapping.RootElement.GetProperty("carbsGrams").GetProperty("sourceAmount").GetDecimal());
            }
        }
        Assert.Equal(1588, compared); Assert.Equal(101, nulls); Assert.Equal(281, portions); Assert.Equal(6, negatives);
    }

    [PostgresFact]
    public async Task SourceConflictRollsBackEveryEarlierPendingInsert()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await using var db = factory.Database();
        var source = UsdaCatalogSource.ReadBundled(); var last = source[^1]; last.SourceRecordSha256 = new string('0', 64);
        db.FoodItems.Add(last); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<FoodCatalogImportException>(() => new FoodCatalogImporter(db).ImportAsync());
        await using var check = factory.Database(); Assert.Equal(1, await check.FoodItems.CountAsync());
    }

    [PostgresFact]
    public async Task TurkishSearchReturnsCandidatesAndPreparationWithoutForcingAnAliasChoice()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        using var client = await Bearer(factory, await Seed(factory));
        foreach (var pair in new[] { ("ÇİĞ", "cig"), ("PİRİNÇ", "pirinc"), ("FISTIK", "fıstık") })
        {
            var left = await List(client, pair.Item1); var right = await List(client, pair.Item2);
            Assert.Equal(left.GetRawText(), right.GetRawText());
        }
        var ambiguous = await List(client, "fıstık"); Assert.True(ambiguous.GetProperty("totalCount").GetInt32() > 1);
        var raw = await List(client, "pirinç", "raw"); var cooked = await List(client, "pirinç", "cooked");
        Assert.NotEmpty(raw.GetProperty("items").EnumerateArray()); Assert.NotEmpty(cooked.GetProperty("items").EnumerateArray());
        Assert.All(raw.GetProperty("items").EnumerateArray(), x => Assert.Equal("raw", x.GetProperty("preparation").GetString()));
        Assert.All(cooked.GetProperty("items").EnumerateArray(), x => Assert.Equal("cooked", x.GetProperty("preparation").GetString()));
        var missing = await List(client, "sentetikeslesmeyenbesin"); Assert.Equal(0, missing.GetProperty("totalCount").GetInt32());
        Assert.Empty(missing.GetProperty("items").EnumerateArray());
    }

    [PostgresFact]
    public async Task PaginationDetailAndNullableValuesMatchTheSourceAndExposeNoPersistenceInternals()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        using var client = await Bearer(factory, await Seed(factory));
        var ids = new List<Guid>();
        for (var page = 1; page <= 4; page++)
        {
            using var response = await client.GetAsync(Root + $"?page={page}&pageSize=100"); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(397, body.GetProperty("totalCount").GetInt32());
            foreach (var row in body.GetProperty("items").EnumerateArray())
            {
                ids.Add(row.GetProperty("id").GetGuid()); Assert.Equal(100, row.GetProperty("servingBasisGrams").GetDecimal());
                Assert.False(row.TryGetProperty("searchText", out _)); Assert.False(row.TryGetProperty("sourceRecordJson", out _));
            }
        }
        Assert.Equal(397, ids.Count); Assert.Equal(397, ids.Distinct().Count());
        await using var db = factory.Database(); var source = await db.FoodItems.Include(x => x.Portions).FirstAsync(x => x.CarbsGrams == null && x.Portions.Any());
        using var detail = await client.GetAsync(Root + "/" + source.Id); Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var output = await detail.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(JsonValueKind.Null, output.GetProperty("carbsGrams").ValueKind);
        Assert.Equal(source.SourceFoodId, output.GetProperty("sourceFoodId").GetString()); Assert.Equal(source.Portions.Count, output.GetProperty("portions").GetArrayLength());
        using var missing = await client.GetAsync(Root + "/" + Guid.NewGuid()); Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var invalid = await client.GetAsync(Root + "/" + source.Id + "?page=1"); Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var bodyRequest = new HttpRequestMessage(HttpMethod.Get, Root + "?page=1&pageSize=20") { Content = JsonContent.Create(new { }) };
        using var withBody = await client.SendAsync(bodyRequest); Assert.Equal(HttpStatusCode.BadRequest, withBody.StatusCode);
    }

    [PostgresFact]
    public async Task AuthorizationUsesCurrentProfilesAndProtectsCookieAndBearerBoundaries()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(webSessions: true);
        using var anonymous = factory.Client(false);
        using var noAuth = await anonymous.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);
        var pending = await Seed(factory, UserRole.Dietitian, approved: false);
        using var pendingClient = await Bearer(factory, pending); using var denied = await pendingClient.GetAsync(Root + "?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var expert = await Seed(factory, UserRole.Dietitian); using var expertClient = await Bearer(factory, expert);
        using var allowed = await expertClient.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using var webExpert = await Cookie(factory, expert, UserRole.Dietitian); using var webAllowed = await webExpert.GetAsync(Root + "?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, webAllowed.StatusCode);
        webExpert.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        using var foreign = await webExpert.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var mixed = await Bearer(factory, expert); mixed.DefaultRequestHeaders.Add("Cookie", "__Host-smart-nutrition-session=invalid");
        using var both = await mixed.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        var admin = await Seed(factory, UserRole.Admin);
        using var adminCookie = await Cookie(factory, admin, UserRole.Admin, mfa: true);
        using var adminAllowed = await adminCookie.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.OK, adminAllowed.StatusCode);
        using var noMfa = await Cookie(factory, admin, UserRole.Admin, mfa: false);
        using var deniedAdmin = await noMfa.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.Unauthorized, deniedAdmin.StatusCode);
        await using var db = factory.Database(); var account = await db.Users.SingleAsync(x => x.Id == expert);
        db.Entry(account).Property(x => x.IsEmailVerified).CurrentValue = false; await db.SaveChangesAsync();
        using var stale = await expertClient.GetAsync(Root + "?page=1&pageSize=20"); Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
    }

    [PostgresFact]
    public async Task PostgresRejectsInvalidValuesDuplicatesAndDeletingReferencedFoods()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory); await using var db = factory.Database();
        var id = await db.FoodItems.Where(x => x.Portions.Any()).Select(x => x.Id).FirstAsync();
        foreach (var sql in new[] { "UPDATE food_items SET calories_kcal=-1", "UPDATE food_items SET protein_grams='NaN'::numeric",
            "UPDATE food_items SET fat_grams='Infinity'::numeric", "UPDATE food_items SET serving_basis_grams=1", "UPDATE food_item_portions SET gram_weight=0" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql)); Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
        var duplicate = UsdaCatalogSource.ReadBundled()[0]; db.FoodItems.Add(duplicate);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(failure.InnerException).SqlState); db.ChangeTracker.Clear();
        var foreign = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM food_items WHERE id={id}"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);
    }

    [PostgresFact]
    public async Task MigrationPreservesLaboratoryRowsAndRefusesPopulatedRollback()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await using var db = factory.Database();
        var migrator = db.GetService<IMigrator>(); await migrator.MigrateAsync("20261128214322_AddLabDocumentSecurity");
        var owner = await Seed(factory); var clientId = await db.ClientProfiles.Where(x => x.UserId == owner).Select(x => x.Id).SingleAsync();
        var now = DateTimeOffset.UtcNow; var lab = new LabReport { ClientId = clientId, CreatedByUserId = owner, CreatedAt = now, UpdatedAt = now, LabName = "Synthetic laboratory" };
        db.LabReports.Add(lab); await db.SaveChangesAsync(); var labId = lab.Id; db.ChangeTracker.Clear();
        await migrator.MigrateAsync(); Assert.Equal(labId, (await db.LabReports.SingleAsync()).Id);
        await new FoodCatalogImporter(db).ImportAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261128214322_AddLabDocumentSecurity"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        await using var check = factory.Database(); Assert.Equal(397, await check.FoodItems.CountAsync()); Assert.Equal(labId, (await check.LabReports.SingleAsync()).Id);
    }

    private static async Task Import(RegistrationApiFactory factory)
    { await using var db = factory.Database(); await new FoodCatalogImporter(db).ImportAsync(); }
    private static async Task<Guid> Seed(RegistrationApiFactory factory, UserRole role = UserRole.Client, bool approved = true)
    {
        await using var db = factory.Database(); var user = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", role,
            "synthetic catalogue test password", DateTimeOffset.UtcNow, new PasswordHasher<User>());
        if (role == UserRole.Client) _ = new ClientProfile(Guid.NewGuid(), user, "Synthetic catalogue client");
        if (role == UserRole.Dietitian) { var profile = new DietitianProfile(user, "Synthetic catalogue expert", "Synthetic license"); db.Entry(profile).Property(x => x.IsVerified).CurrentValue = approved; }
        db.Users.Add(user); db.Entry(user).Property(x => x.IsEmailVerified).CurrentValue = true; await db.SaveChangesAsync(); return user.Id;
    }
    private static async Task<HttpClient> Bearer(RegistrationApiFactory factory, Guid id)
    {
        await using var db = factory.Database(); var user = await db.Users.SingleAsync(x => x.Id == id);
        var jwt = new JwtAccessTokenService(Options.Create(factory.Jwt.Options), TimeProvider.System).Issue(user);
        var client = factory.Client(false); client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.AccessToken); return client;
    }
    private static async Task<HttpClient> Cookie(RegistrationApiFactory factory, Guid id, UserRole role, bool mfa = false)
    {
        await using var db = factory.Database(); var now = DateTimeOffset.UtcNow; var session = new AuthSession(id, now, mfa);
        db.AuthSessions.Add(session); await db.SaveChangesAsync();
        var format = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("WebSession").TicketDataFormat;
        var cookie = format.Protect(new AuthenticationTicket(WebSessionService.CreatePrincipal(session, role),
            new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddHours(8) }, "WebSession"));
        var client = factory.Client(false); client.DefaultRequestHeaders.Add("Cookie", "__Host-smart-nutrition-session=" + cookie); return client;
    }
    private static Task<JsonElement> List(HttpClient client, string q, string? preparation = null) => client.GetFromJsonAsync<JsonElement>(
        Root + "?page=1&pageSize=100&q=" + Uri.EscapeDataString(q) + (preparation is null ? "" : "&preparation=" + preparation));
}
