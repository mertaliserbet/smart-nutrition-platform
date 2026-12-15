using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public async Task ConcurrentAndRepeatedImportsKeepStableIdsAndEveryBundledRecord()
    {
        var bundled = ProjectFoodCatalog.ReadBundled();
        await using var factory = await RegistrationApiFactory.CreateAsync();
        await using var first = factory.Database(); await using var second = factory.Database();
        var results = await Task.WhenAll(new FoodCatalogImporter(first).ImportAsync(), new FoodCatalogImporter(second).ImportAsync());
        Assert.Equal(bundled.Count, results.Sum(x => x.Created)); Assert.Equal(bundled.Count, results.Sum(x => x.Unchanged));
        var ids = await first.FoodItems.AsNoTracking().OrderBy(x => x.SourceFoodId).Select(x => x.Id).ToArrayAsync();
        var repeat = await new FoodCatalogImporter(first).ImportAsync();
        Assert.Equal((0, bundled.Count, 0, 0), (repeat.Created, repeat.Unchanged, repeat.Retired, repeat.NullNutrientValues));
        Assert.Equal(bundled.Sum(x => x.Portions.Count), await first.FoodItemPortions.CountAsync());
        Assert.Equal(ids, await first.FoodItems.AsNoTracking().OrderBy(x => x.SourceFoodId).Select(x => x.Id).ToArrayAsync());
        Assert.False(first.Database.HasPendingModelChanges());
    }

    [PostgresFact]
    public async Task EveryPersistedValueAndPortionMatchesTheBundledFile()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        var bundled = ProjectFoodCatalog.ReadBundled().ToDictionary(x => x.SourceFoodId);
        await using var db = factory.Database();
        var saved = await db.FoodItems.AsNoTracking().Include(x => x.Portions).ToListAsync();
        Assert.Equal(bundled.Count, saved.Count);
        foreach (var row in saved)
        {
            var expected = bundled[row.SourceFoodId];
            Assert.Equal((expected.Name, expected.Preparation, expected.Category, expected.SourceDataType, expected.SourceRecordSha256),
                (row.Name, row.Preparation, row.Category, row.SourceDataType, row.SourceRecordSha256));
            Assert.Equal(new[] { expected.CaloriesKcal, expected.ProteinGrams, expected.CarbsGrams, expected.FatGrams },
                new[] { row.CaloriesKcal, row.ProteinGrams, row.CarbsGrams, row.FatGrams });
            Assert.True(row.IsActive); Assert.Equal("project", row.DataSource); Assert.Equal(100m, row.ServingBasisGrams);
            Assert.Equal(expected.Portions.Select(x => (x.SourcePortionId, x.Label, x.GramWeight)).Order(),
                row.Portions.Select(x => (x.SourcePortionId, x.Label, x.GramWeight)).Order());
        }
    }

    [PostgresFact]
    public async Task ChangedRecordWithoutANewVersionRollsBackEveryPendingChange()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await using var db = factory.Database();
        var source = ProjectFoodCatalog.ReadBundled(); var last = source[^1]; last.SourceRecordSha256 = new string('0', 64);
        db.FoodItems.Add(last); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var error = await Assert.ThrowsAsync<FoodCatalogImportException>(() => new FoodCatalogImporter(db).ImportAsync());
        Assert.Contains(last.SourceFoodId, error.Message);
        await using var check = factory.Database(); Assert.Equal(1, await check.FoodItems.CountAsync());
    }

    [PostgresFact]
    public async Task NewVersionsRetireOldOnesAndAChangedIngredientRequiresItsDishesToBeVersioned()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        await using var db = factory.Database(); var importer = new FoodCatalogImporter(db);
        var oldRice = await db.FoodItems.AsNoTracking().SingleAsync(x => x.SourceFoodId == "pirinc");
        var oldPilaf = await db.FoodItems.AsNoTracking().SingleAsync(x => x.SourceFoodId == "pirinc-pilavi");

        var file = Bundled(); var rice = Record(file, "pirinc"); rice["version"] = 2; rice["per100g"]!["caloriesKcal"] = 365;
        var error = await Assert.ThrowsAsync<FoodCatalogImportException>(() => importer.ImportAsync(Read(file)));
        Assert.Contains("sürümünü 2 yapın", error.Message); db.ChangeTracker.Clear();

        foreach (var dish in DishesUsing(file, "pirinc")) dish["version"] = 2;
        var result = await importer.ImportAsync(Read(file)); db.ChangeTracker.Clear();
        Assert.Equal(1 + DishesUsing(file, "pirinc").Count, result.Created); Assert.Equal(0, result.Retired);
        Assert.False((await db.FoodItems.SingleAsync(x => x.Id == oldRice.Id)).IsActive);
        Assert.False((await db.FoodItems.SingleAsync(x => x.Id == oldPilaf.Id)).IsActive);
        var pilaf = await db.FoodItems.SingleAsync(x => x.SourceFoodId == "pirinc-pilavi" && x.IsActive);
        Assert.Equal("2", pilaf.SourceVersion); Assert.True(pilaf.CaloriesKcal < oldPilaf.CaloriesKcal);

        var removed = (JsonArray)file["foods"]!; var ayran = Record(file, "ayran"); removed.Remove(ayran);
        Assert.Equal(1, (await importer.ImportAsync(Read(file))).Retired); db.ChangeTracker.Clear();
        Assert.False(await db.FoodItems.AnyAsync(x => x.SourceFoodId == "ayran" && x.IsActive));
        removed.Add(ayran); await importer.ImportAsync(Read(file)); db.ChangeTracker.Clear();
        Assert.True(await db.FoodItems.AnyAsync(x => x.SourceFoodId == "ayran" && x.IsActive));

        var older = Bundled();
        var downgrade = await Assert.ThrowsAsync<FoodCatalogImportException>(() => importer.ImportAsync(Read(older)));
        Assert.Contains("sürüm geri alınamaz", downgrade.Message);
    }

    [PostgresFact]
    public async Task RetiredUsdaRowsStayReadableByIdButLeaveSearchAndListing()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        await using var db = factory.Database(); var retired = RetiredUsdaRow(); db.FoodItems.Add(retired); await db.SaveChangesAsync();
        using var client = await Bearer(factory, await Seed(factory));
        var all = await client.GetFromJsonAsync<JsonElement>(Root + "?page=1&pageSize=100");
        Assert.Equal(ProjectFoodCatalog.ReadBundled().Count, all.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(all.GetProperty("items").EnumerateArray(), x => x.GetProperty("dataSource").GetString() == "usda");
        Assert.Equal(0, (await List(client, "sentetik eski kayit")).GetProperty("totalCount").GetInt32());
        var detail = await client.GetFromJsonAsync<JsonElement>(Root + "/" + retired.Id);
        Assert.False(detail.GetProperty("isActive").GetBoolean()); Assert.Equal(JsonValueKind.Null, detail.GetProperty("category").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("carbsGrams").ValueKind);
    }

    [PostgresFact]
    public async Task TurkishSearchReturnsCandidatesAndPreparationWithoutForcingAnAliasChoice()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        using var client = await Bearer(factory, await Seed(factory));
        foreach (var pair in new[] { ("ÇORBA", "corba"), ("PİRİNÇ", "pirinc"), ("ıspanak", "ISPANAK") })
        {
            var left = await List(client, pair.Item1); var right = await List(client, pair.Item2);
            Assert.Equal(left.GetRawText(), right.GetRawText()); Assert.True(left.GetProperty("totalCount").GetInt32() > 0);
        }
        var ambiguous = await List(client, "mercimek"); Assert.True(ambiguous.GetProperty("totalCount").GetInt32() > 1);
        foreach (var (term, preparation) in new[] { ("pirinç", "raw"), ("pirinç", "cooked"), ("yoğurt", "ready") })
        {
            var rows = (await List(client, term, preparation)).GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(rows); Assert.All(rows, x => Assert.Equal(preparation, x.GetProperty("preparation").GetString()));
        }
        var missing = await List(client, "sentetikeslesmeyenbesin"); Assert.Equal(0, missing.GetProperty("totalCount").GetInt32());
        Assert.Empty(missing.GetProperty("items").EnumerateArray());
    }

    [PostgresFact]
    public async Task PaginationDetailAndCategoriesExposeNoPersistenceInternals()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await Import(factory);
        using var client = await Bearer(factory, await Seed(factory));
        var total = ProjectFoodCatalog.ReadBundled().Count; var ids = new List<Guid>();
        for (var page = 1; page <= (total + 19) / 20; page++)
        {
            using var response = await client.GetAsync(Root + $"?page={page}&pageSize=20"); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(total, body.GetProperty("totalCount").GetInt32());
            foreach (var row in body.GetProperty("items").EnumerateArray())
            {
                ids.Add(row.GetProperty("id").GetGuid()); Assert.Equal(100, row.GetProperty("servingBasisGrams").GetDecimal());
                Assert.True(row.GetProperty("isActive").GetBoolean()); Assert.Contains(row.GetProperty("category").GetString()!, ProjectFoodCatalog.Categories);
                Assert.False(row.TryGetProperty("searchText", out _)); Assert.False(row.TryGetProperty("sourceRecordJson", out _));
            }
        }
        Assert.Equal(total, ids.Count); Assert.Equal(total, ids.Distinct().Count());
        await using var db = factory.Database(); var source = await db.FoodItems.Include(x => x.Portions).FirstAsync(x => x.SourceFoodId == "mercimek-corbasi");
        using var detail = await client.GetAsync(Root + "/" + source.Id); Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var output = await detail.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("dish", "soups", "Pişmiş"), (output.GetProperty("sourceDataType").GetString(), output.GetProperty("category").GetString(), output.GetProperty("preparationDescription").GetString()));
        Assert.Equal("recipe", output.GetProperty("nutrientMapping").GetProperty("method").GetString());
        Assert.Equal(source.Portions.Count, output.GetProperty("portions").GetArrayLength());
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
        foreach (var sql in new[] { "UPDATE food_items SET category=NULL", "UPDATE food_items SET preparation='unknown'",
            "UPDATE food_items SET data_source='usda'", "UPDATE food_items SET source_data_type='Foundation'" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql)); Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
        var second = ProjectFoodCatalog.ReadBundled().Single(x => x.SourceFoodId == "pirinc"); second.SourceVersion = "2"; db.FoodItems.Add(second);
        var active = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); // two active versions of one record
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(active.InnerException).SqlState); db.ChangeTracker.Clear();
        var retired = RetiredUsdaRow(); retired.IsActive = true; db.FoodItems.Add(retired);
        var usda = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(usda.InnerException).SqlState); db.ChangeTracker.Clear();
        var duplicate = ProjectFoodCatalog.ReadBundled()[0]; db.FoodItems.Add(duplicate);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(failure.InnerException).SqlState); db.ChangeTracker.Clear();
        var foreign = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM food_items WHERE id={id}"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);
    }

    [PostgresFact]
    public async Task MigrationRetiresExistingUsdaRowsWithoutDeletingThem()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); await using var db = factory.Database();
        var migrator = db.GetService<IMigrator>(); await migrator.MigrateAsync("20261208180126_AddNutritionPlanTemplates");
        var id = await LegacyFoodRow.InsertAsync(db);
        await migrator.MigrateAsync();
        var row = await db.FoodItems.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.False(row.IsActive); Assert.Null(row.Category); Assert.Equal(50m, row.CaloriesKcal);
        await new FoodCatalogImporter(db).ImportAsync();
        Assert.Equal(ProjectFoodCatalog.ReadBundled().Count + 1, await db.FoodItems.CountAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261208180126_AddNutritionPlanTemplates"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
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
        await using var check = factory.Database(); Assert.Equal(ProjectFoodCatalog.ReadBundled().Count, await check.FoodItems.CountAsync()); Assert.Equal(labId, (await check.LabReports.SingleAsync()).Id);
    }

    private static JsonObject Bundled()
    {
        using var stream = typeof(FoodItem).Assembly.GetManifestResourceStream(ProjectFoodCatalog.ResourceName)!;
        return JsonNode.Parse(stream)!.AsObject();
    }
    private static IReadOnlyList<FoodItem> Read(JsonObject file) => ProjectFoodCatalog.Read(Encoding.UTF8.GetBytes(file.ToJsonString()));
    private static JsonObject Record(JsonObject file, string id) => file["foods"]!.AsArray().Select(x => x!.AsObject()).Single(x => (string?)x["id"] == id);
    private static List<JsonObject> DishesUsing(JsonObject file, string id) => file["foods"]!.AsArray().Select(x => x!.AsObject())
        .Where(x => x["recipe"]?["ingredients"]?.AsArray().Any(part => (string?)part!["id"] == id) == true).ToList();
    // A synthetic row shaped like the retired USDA catalogue, kept only for meals that already reference it.
    internal static FoodItem RetiredUsdaRow() => new()
    {
        Name = "Sentetik eski kayıt", OriginalName = "Synthetic retired row", Preparation = "unknown", PreparationDescription = "Belirtilmemiş",
        CaloriesKcal = 100, ProteinGrams = 1, CarbsGrams = null, FatGrams = 1, DataSource = "usda", SourceFoodId = "999999",
        SourceDataType = "SR Legacy", SourceVersion = "2018-04", SourceUrl = "https://example.test/retired", SourceArchiveSha256 = new string('a', 64),
        License = "synthetic", LicenseUrl = "https://example.test/license", SourceRecordSha256 = new string('b', 64),
        NormalizedName = "sentetik eski kayit", SearchText = "sentetik eski kayit", Category = null, IsActive = false
    };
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
