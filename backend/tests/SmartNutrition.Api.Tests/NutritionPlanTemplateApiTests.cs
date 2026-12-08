using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed class NutritionPlanTemplateApiTests
{
    private const string Root = "/api/v1/nutrition-plan-templates";
    private static object Body(string title = "Synthetic template", int? carbs = null, object? items = null) => new
    {
        title, dailyCaloriesTargetKcal = 1800m, dailyWaterTargetMl = (decimal?)null, carbsTargetPercent = carbs, proteinTargetPercent = carbs is null ? (int?)null : 30,
        fatTargetPercent = carbs is null ? (int?)null : 20,
        items = items ?? new object[] { new { mealType = "afternoon_snack", description = "Synthetic yogurt", sortOrder = 0, dayOfWeek = (int?)null } },
    };

    [PostgresFact]
    public async Task DietitianCreatesListsReplacesAndDeletesOnlyOwnTemplates()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync();
        using var owner = Bearer(factory, await Expert(factory)); using var other = Bearer(factory, await Expert(factory));
        using var created = await owner.PostAsJsonAsync(Root, Body(carbs: 50)); Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var template = await created.Content.ReadFromJsonAsync<JsonElement>(); var id = template.GetProperty("id").GetGuid();
        Assert.Equal(new[] { "carbsTargetPercent", "createdAt", "dailyCaloriesTargetKcal", "dailyWaterTargetMl", "fatTargetPercent", "id", "items", "proteinTargetPercent", "title", "updatedAt" },
            template.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal("afternoon_snack", template.GetProperty("items")[0].GetProperty("mealType").GetString());

        var page = await owner.GetFromJsonAsync<JsonElement>($"{Root}?page=1&pageSize=10"); Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await other.GetFromJsonAsync<JsonElement>($"{Root}?page=1&pageSize=10")).GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsJsonAsync($"{Root}/{id}", Body("Foreign"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Root}/{id}")).StatusCode);

        using var replaced = await owner.PatchAsJsonAsync($"{Root}/{id}", Body("Renamed template")); Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var renamed = await replaced.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Renamed template", renamed.GetProperty("title").GetString()); Assert.Equal(JsonValueKind.Null, renamed.GetProperty("carbsTargetPercent").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Root}/{id}")).StatusCode);
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>($"{Root}?page=1&pageSize=10")).GetProperty("totalCount").GetInt32());
    }

    [PostgresFact]
    public async Task TemplatesUseProgramValidationAndAreDietitianOnly()
    {
        await using var factory = await RegistrationApiFactory.CreateAsync(); using var expert = Bearer(factory, await Expert(factory));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await expert.PostAsJsonAsync(Root, Body(carbs: 10))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await expert.PostAsJsonAsync(Root, Body(items: Array.Empty<object>()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await expert.PostAsJsonAsync(Root, Body(items: new object[] {
            new { mealType = "lunch", description = "Synthetic food", sortOrder = 0, foodItemId = Guid.NewGuid(), servings = 1m } }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await expert.GetAsync($"{Root}?page=1&pageSize=101")).StatusCode);
        await using (var db = factory.Database())
        {
            var user = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", UserRole.Client, "Synthetic template password", DateTimeOffset.UtcNow, new PasswordHasher<User>());
            _ = new ClientProfile(Guid.NewGuid(), user, "Synthetic client"); db.Users.Add(user); db.Entry(user).Property(x => x.IsEmailVerified).CurrentValue = true;
            await db.SaveChangesAsync();
            using var client = Bearer(factory, user, "client");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Root, Body())).StatusCode);
        }
    }

    private static async Task<User> Expert(RegistrationApiFactory factory)
    {
        await using var db = factory.Database();
        var user = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", UserRole.Dietitian, "Synthetic template password", DateTimeOffset.UtcNow, new PasswordHasher<User>());
        var profile = new DietitianProfile(user, "Synthetic template expert", "Synthetic license");
        db.Users.Add(user); db.Entry(user).Property(x => x.IsEmailVerified).CurrentValue = true; db.Entry(profile).Property(x => x.IsVerified).CurrentValue = true;
        await db.SaveChangesAsync(); return user;
    }
    private static HttpClient Bearer(RegistrationApiFactory factory, User user, string context = "dietitian")
    {
        var client = factory.Client(false); var jwt = new JwtAccessTokenService(Options.Create(factory.Jwt.Options), TimeProvider.System).Issue(user);
        client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.AccessToken); client.DefaultRequestHeaders.Add("X-Profile-Context", context); return client;
    }
}
