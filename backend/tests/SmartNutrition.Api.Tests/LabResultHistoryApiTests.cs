using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

// Synthetic data only. Cross-report history: accepted rows of current verified versions, exact analyte/unit.
public sealed partial class LabReportApiTests
{
    private const string GlucoseCode = "2345-7", GlucoseName = "Glucose [Mass/volume] in Serum or Plasma";
    private static string History(Guid client, string code = GlucoseCode, string unit = "mg/dL", int page = 1, int size = 100, string? consistency = null) =>
        $"/api/v1/dietitian/clients/{client}/lab-reports/result-history?testCode={Uri.EscapeDataString(code)}&unit={Uri.EscapeDataString(unit)}&page={page}&pageSize={size}" +
        (consistency is null ? "" : $"&consistencyToken={Uri.EscapeDataString(consistency)}");
    private static object Glucose(string raw, decimal? value, string comparator = "equal", string unit = "mg/dL", string? sourceDate = null,
        string? sourceAt = null, string dateKind = "unknown", string code = GlucoseCode, string name = GlucoseName) =>
        new { testCode = code, testName = name, rawValue = raw, value, comparator, unit, rawReference = "70-100", referenceLow = 70m, referenceHigh = 100m, sourceDate, sourceAt, dateKind };

    private static async Task ManualConsent(HttpClient owner, Pair p)
    { var consent = await Consent(owner, p.Relationship.Id); using var grant = await Grant(owner, p.Relationship.Id, consent.Id); await Status(grant, 201); }

    // Creates a manual report through the API, accepts or excludes each row, and optionally verifies the result version.
    private static async Task<LabReportSummaryResponse> Manual(RegistrationApiFactory f, HttpClient expert, Pair p, object[] rows,
        string? collectedDate = null, bool verify = true, int[]? exclude = null)
    {
        using var create = await expert.PostAsJsonAsync(Root, new { clientId = p.Client.Id, labName = "Synthetic lab", collectedDate, results = rows });
        await Status(create, 201); var report = (await create.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
        await using var db = f.Database();
        var ids = await db.LabResults.Where(x => x.LabReportId == report.Id).OrderBy(x => x.Position).Select(x => x.Id).ToListAsync();
        report = await Correct(expert, report.Id, 1, ids.Select((id, i) => exclude?.Contains(i) == true
            ? (object)new { operation = "update", resultId = id, reviewStatus = "excluded", reviewReason = "Synthetic exclusion" }
            : new { operation = "update", resultId = id, reviewStatus = "accepted" }).ToArray());
        if (verify) { using var proof = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = report.VersionNumber }); await Status(proof, 201); }
        return report;
    }
    private static async Task<JsonElement> Read(HttpClient expert, string path, int status = 200)
    { using var response = await expert.GetAsync(path); await Status(response, status); return await response.Content.ReadFromJsonAsync<JsonElement>(); }
    private static string[] Raw(JsonElement body) => body.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("rawValue").GetString()!).ToArray();

    [PostgresFact]
    public async Task ResultHistoryKeepsExactAnalyteUnitSeriesAcrossVerifiedReportsWithRawValuesAndDates()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian"); await ManualConsent(owner, p);
        var first = await Manual(f, expert, p, [
            Glucose("90", 90), Glucose("5.0", 5m, unit: "mmol/L"), Glucose("140", 140, code: "2951-2", name: "Sodium [Moles/volume] in Serum or Plasma", unit: "mmol/L"),
            Glucose("88", 88, code: null!, name: "Glukoz"), Glucose("<70", 70, comparator: "less_than"), Glucose("Negatif", null, comparator: null!),
            Glucose("0", 0), Glucose("-1", -1), Glucose("77", 77)], collectedDate: "2026-01-10", exclude: [8]);
        var second = await Manual(f, expert, p, [Glucose("100", 100, sourceDate: "2026-02-01", dateKind: "result"),
            Glucose("105", 105, sourceDate: "2026-02-01", dateKind: "result"), Glucose("95", 95), Glucose("99", 99, sourceAt: "2026-01-20T08:30:00+03:00", dateKind: "collection")]);
        await Manual(f, expert, p, [Glucose("120", 120)], collectedDate: "2025-12-01", verify: false);
        var stale = await Manual(f, expert, p, [Glucose("130", 130)], collectedDate: "2025-11-01");
        await Correct(expert, stale.Id, stale.VersionNumber, [new { operation = "add", testName = "Synthetic extra", rawValue = "1", dateKind = "unknown" }]);

        var body = await Read(expert, History(p.Client.Id));
        Assert.Equal(["90", "<70", "Negatif", "0", "-1", "99", "100", "105", "95"], Raw(body));
        Assert.Equal(9, body.GetProperty("totalCount").GetInt32()); Assert.Equal(LabAnalyteUnits.Version, body.GetProperty("analyteSource").GetString());
        var items = body.GetProperty("items").EnumerateArray().ToArray();
        Assert.All(items[..5], x => { Assert.Equal(first.Id, x.GetProperty("labReportId").GetGuid()); Assert.Equal("report", x.GetProperty("dateSource").GetString());
            Assert.Equal("2026-01-10", x.GetProperty("date").GetString()); Assert.Equal(JsonValueKind.Null, x.GetProperty("dateAt").ValueKind);
            Assert.Equal("collection", x.GetProperty("dateKind").GetString()); Assert.Equal(first.VersionNumber, x.GetProperty("versionNumber").GetInt32()); });
        Assert.Equal("less_than", items[1].GetProperty("comparator").GetString()); Assert.Equal(JsonValueKind.Null, items[2].GetProperty("value").ValueKind);
        Assert.Equal(0m, items[3].GetProperty("value").GetDecimal()); Assert.Equal(-1m, items[4].GetProperty("value").GetDecimal());
        Assert.Equal("result", items[5].GetProperty("dateSource").GetString()); Assert.Equal(JsonValueKind.Null, items[5].GetProperty("date").ValueKind);
        Assert.All(items[6..8], x => { Assert.Equal("2026-02-01", x.GetProperty("date").GetString()); Assert.Equal("result", x.GetProperty("dateKind").GetString()); });
        Assert.Equal("none", items[8].GetProperty("dateSource").GetString()); Assert.Equal("unknown", items[8].GetProperty("dateKind").GetString());
        Assert.Equal(JsonValueKind.Null, items[8].GetProperty("date").ValueKind);
        Assert.All(items, x => { Assert.Equal("mg/dL", x.GetProperty("unit").GetString()); Assert.Equal("70-100", x.GetProperty("rawReference").GetString()); });
        Assert.Equal(second.VersionNumber, items[6].GetProperty("versionNumber").GetInt32());

        Assert.Equal(["140"], Raw(await Read(expert, History(p.Client.Id, "2951-2", "mmol/L"))));
        foreach (var bad in new[] { History(p.Client.Id, unit: "mmol/L"), History(p.Client.Id, "0000-0"), History(p.Client.Id, consistency: ""),
            $"/api/v1/dietitian/clients/{p.Client.Id}/lab-reports/result-history?page=1&pageSize=10&testCode={GlucoseCode}",
            History(p.Client.Id) + "&extra=1", History(p.Client.Id, size: 101) })
            await Read(expert, bad, 400);
    }

    [PostgresFact]
    public async Task ResultHistoryPagingRejectsMixedContentVersionsAfterCorrectionOrVerificationChange()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian"); await ManualConsent(owner, p);
        var a = await Manual(f, expert, p, [Glucose("80", 80)], collectedDate: "2026-01-01");
        await Manual(f, expert, p, [Glucose("81", 81)], collectedDate: "2026-02-01");
        await Manual(f, expert, p, [Glucose("82", 82)], collectedDate: "2026-03-01");
        var page1 = await Read(expert, History(p.Client.Id, size: 2)); var token = page1.GetProperty("consistencyToken").GetString()!;
        Assert.Equal(["80", "81"], Raw(page1)); Assert.Equal(3, page1.GetProperty("totalCount").GetInt32());
        Assert.Equal(["82"], Raw(await Read(expert, History(p.Client.Id, page: 2, size: 2, consistency: token))));
        await using var db = f.Database(); var row = await db.LabResults.SingleAsync(x => x.LabReportId == a.Id);
        var corrected = await Correct(expert, a.Id, a.VersionNumber, [new { operation = "update", resultId = row.Id, rawValue = "85", value = 85 }]);
        await Read(expert, History(p.Client.Id, page: 2, size: 2, consistency: token), 409);
        var restarted = await Read(expert, History(p.Client.Id, size: 2)); Assert.Equal(["81", "82"], Raw(restarted));
        Assert.NotEqual(token, restarted.GetProperty("consistencyToken").GetString());
        using var proof = await expert.PostAsJsonAsync($"{Root}/{a.Id}/verifications", new { expectedVersionNumber = corrected.VersionNumber }); await Status(proof, 201);
        await Read(expert, History(p.Client.Id, page: 2, size: 2, consistency: restarted.GetProperty("consistencyToken").GetString()), 409);
        Assert.Equal(["85", "81", "82"], Raw(await Read(expert, History(p.Client.Id))));
        // The corrected report counts once with its current version; the earlier version is not a separate measurement.
        var items = (await Read(expert, History(p.Client.Id))).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(corrected.VersionNumber, items[0].GetProperty("versionNumber").GetInt32());
    }

    [PostgresFact]
    public async Task ResultHistoryFollowsPerReportSharingDeletionConsentRelationshipAndRoleLimits()
    {
        await using var f = await Host(new TestScanner(), web: true); var p = await Seed(f); var other = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian"); await ManualConsent(owner, p);
        var a = await Manual(f, expert, p, [Glucose("70", 70)], collectedDate: "2026-01-01");
        var b = await Manual(f, expert, p, [Glucose("71", 71)], collectedDate: "2026-02-01");
        await Manual(f, expert, p, [Glucose("72", 72)], collectedDate: "2026-03-01");
        Assert.Equal(["70", "71", "72"], Raw(await Read(expert, History(p.Client.Id))));

        using var unshare = await Share(owner, a.Id, p.Relationship.Id, false); await Status(unshare, 200);
        var afterUnshare = await Read(expert, History(p.Client.Id)); Assert.Equal(["71", "72"], Raw(afterUnshare)); Assert.Equal(2, afterUnshare.GetProperty("totalCount").GetInt32());
        using var deleted = await owner.DeleteAsync($"{Root}/{b.Id}"); await Status(deleted, 204);
        Assert.Equal(["72"], Raw(await Read(expert, History(p.Client.Id))));

        using var foreignExpert = Bearer(f, other.Expert, "dietitian"); await Read(foreignExpert, History(p.Client.Id), 404);
        await Read(expert, History(other.Client.Id), 404);
        await Read(owner, History(p.Client.Id), 403);
        var admin = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", UserRole.Admin, Password, DateTimeOffset.UtcNow, new PasswordHasher<User>());
        using (var scope = f.Services.CreateScope())
        {
            var mfa = scope.ServiceProvider.GetRequiredService<AdminMfaService>().Initialize(admin, DateTimeOffset.UtcNow);
            await using (var db = f.Database()) { db.Users.Add(admin); await db.SaveChangesAsync(); }
            using var web = f.Client(); await Login(web, admin.Email, mfa.RecoveryCodes[0]); await Read(web, History(p.Client.Id), 403);
        }

        await using (var db = f.Database())
        {
            var consent = await db.ConsentRecords.SingleAsync(x => x.RelationshipId == p.Relationship.Id);
            using var withdrawn = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(withdrawn, 204);
        }
        await Read(expert, History(p.Client.Id), 403);
        using var ended = await owner.PostAsync($"/api/v1/dietitian-relationships/{p.Relationship.Id}/end", null); await Status(ended, 200);
        await Read(expert, History(p.Client.Id), 404);
    }
}
