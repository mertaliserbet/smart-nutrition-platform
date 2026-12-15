using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Npgsql;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.FoodAnalyses;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed class FoodAnalysisMealApiTests
{
    private const string Meals = "/api/v1/meal-logs";
    private static string Analysis(Guid id, string action) => $"/api/v1/food-analyses/{id}/{action}";
    private sealed record Actor(Guid UserId, Guid ProfileId);

    [PostgresFact]
    public async Task ManualAndAiHttpCreateDetailAndListKeepTheExistingClientKeySets()
    {
        await using var factory = await Factory(); var actor = await Seed(factory); using var client = await Bearer(factory, actor.UserId);
        var analysisId = await SeedAnalysis(factory, actor.ProfileId); var food = await PortionFood(factory);
        using var manual = await client.PostAsJsonAsync(Meals, new { mealType="lunch",consumedAt="2026-11-30T12:00:00Z",source="manual",
            items=new[] {new {displayName="Sentetik manuel öğün",isEstimated=false,caloriesKcal=(decimal?)null}} });
        using var ai = await client.PostAsJsonAsync(Meals, Body(analysisId, [FoodAnalysisMealTests.Item(food.Id)]));
        foreach (var created in new[] { manual, ai })
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadFromJsonAsync<JsonElement>(); AssertLegacyMealKeys(body);
            using var detail = await client.GetAsync(created.Headers.Location); Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            AssertLegacyMealKeys(await detail.Content.ReadFromJsonAsync<JsonElement>());
        }
        var page = await client.GetFromJsonAsync<JsonElement>(Meals + "?page=1&pageSize=10");
        Assert.Equal(new[] {"items","totalCount"}, page.EnumerateObject().Select(x=>x.Name).Order().ToArray());
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        Assert.All(page.GetProperty("items").EnumerateArray(), AssertLegacyMealKeys);
        Assert.Equal(new[] {"ai_assisted","manual"}, page.GetProperty("items").EnumerateArray().Select(x=>x.GetProperty("source").GetString()).Order().ToArray());
        await using var db = factory.Database();
        Assert.NotNull((await db.MealLogs.SingleAsync(x=>x.FoodAnalysisId==analysisId)).FoodAnalysisConfirmedAt);
        Assert.Null((await db.MealLogs.SingleAsync(x=>x.Source==RecordSource.Manual)).FoodAnalysisConfirmedAt);
    }

    [PostgresFact]
    public async Task ChickenRiceCanBecomeTwoCatalogueIngredientsButWholePlusIngredientStillFails()
    {
        await using var factory = await Factory(); var actor = await Seed(factory); using var client = await Bearer(factory, actor.UserId);
        var id = await SeedAnalysis(factory, actor.ProfileId, FoodAnalysisMealTests.Analysis(FoodAnalysisMealTests.Suggestion("Tavuklu pilav", "mixed", ["Pirinç","Tavuk"])));
        await using var db = factory.Database();
        var rice = await db.FoodItems.AsNoTracking().OrderBy(x=>x.SourceFoodId).FirstAsync(x=>x.Preparation=="cooked" && x.SearchText.Contains("pirinc"));
        var chicken = await db.FoodItems.AsNoTracking().OrderBy(x=>x.SourceFoodId).FirstAsync(x=>x.Preparation=="cooked" && x.SearchText.Contains("tavuk"));
        var overlapping = new[] {FoodAnalysisMealTests.Item(null,200,"Tavuklu pilav",0),FoodAnalysisMealTests.Item(rice.Id,120,"Pirinç",0)};
        using var invalidPreview = await client.PostAsJsonAsync(Analysis(id,"meal-preview"), new {items=overlapping}); Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidPreview.StatusCode);
        using var invalidMeal = await client.PostAsJsonAsync(Meals, Body(id, overlapping)); Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidMeal.StatusCode);
        var ingredients = new[] {FoodAnalysisMealTests.Item(rice.Id,120,"Pirinç",0),FoodAnalysisMealTests.Item(chicken.Id,80,"Tavuk",0)};
        var preview = await Preview(client,id,ingredients); Assert.Equal(2,preview.Items.Count); Assert.All(preview.Items,x=>Assert.Equal(0,x.SuggestionIndex));
        using var saved = await client.PostAsJsonAsync(Meals,Body(id,ingredients)); Assert.Equal(HttpStatusCode.Created,saved.StatusCode);
        var meal = (await saved.Content.ReadFromJsonAsync<MealLogResponse>())!;
        Assert.Equal(new Guid?[] {rice.Id,chicken.Id},meal.Items.Select(x=>x.FoodItemId)); Assert.Equal(2,await db.MealLogItems.CountAsync());
    }

    [PostgresFact]
    public async Task ProjectCatalogueReturnsExactDishAmbiguousAndUnmatchedCandidatesWithoutSelectingOne()
    {
        await using var factory = await Factory(); var actor = await Seed(factory); using var client = await Bearer(factory, actor.UserId);
        var id = await SeedAnalysis(factory,actor.ProfileId,FoodAnalysisMealTests.Analysis(
            FoodAnalysisMealTests.Suggestion("BULGUR, HAŞLANMIŞ","cooked"),FoodAnalysisMealTests.Suggestion("PİRİNÇ"),
            FoodAnalysisMealTests.Suggestion("Sentetik bilinmeyen yemek","mixed"),FoodAnalysisMealTests.Suggestion("Kırmızı mercimek çorbası","mixed")));
        using var response = await client.GetAsync(Analysis(id,"matches")); Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        Assert.Contains("no-store",response.Headers.CacheControl!.ToString());
        var body = (await response.Content.ReadFromJsonAsync<FoodAnalysisMatchesResponse>())!;
        Assert.Null(body.MealLogId); Assert.Equal(4,body.Matches.Count);
        Assert.Equal("exact",body.Matches[0].Status); Assert.Equal("cooked",Assert.Single(body.Matches[0].Candidates).FoodItem.Preparation);
        Assert.Equal("ambiguous",body.Matches[1].Status); Assert.True(body.Matches[1].TotalCandidateCount>1);
        Assert.Contains(body.Matches[1].Candidates,x=>x.FoodItem.Preparation=="raw"); Assert.Contains(body.Matches[1].Candidates,x=>x.FoodItem.Preparation=="cooked");
        Assert.Equal("unmatched",body.Matches[2].Status); Assert.Empty(body.Matches[2].Candidates);
        // A Turkish dish seen in a photo matches the project's standard-recipe record by its alias.
        Assert.Equal("exact",body.Matches[3].Status); var soup=Assert.Single(body.Matches[3].Candidates);
        Assert.Equal(("alias","Mercimek çorbası","dish","project"),(soup.MatchKind,soup.FoodItem.Name,soup.FoodItem.SourceDataType,soup.FoodItem.DataSource));
        Assert.NotNull(soup.FoodItem.CaloriesKcal);
        await using var db=factory.Database(); Assert.Equal(0,await db.MealLogs.CountAsync());
    }

    [PostgresFact]
    public async Task PreviewCalculatesSourcePortionsAndPartialTotalsWithoutSavingOrConfirmingAnything()
    {
        await using var factory=await Factory(); var owner=await Seed(factory); using var client=await Bearer(factory,owner.UserId);
        var id=await SeedAnalysis(factory,owner.ProfileId); var food=await PortionFood(factory); var portion=food.Portions[0];
        var items=new[] { new MealLogItemRequest { DisplayName="Düzeltilmiş katalog seçimi",IsEstimated=false,FoodItemId=food.Id,SourcePortionId=portion.SourcePortionId,PortionAmount=0.5m,SuggestionIndex=0 },
            FoodAnalysisMealTests.Item(null,grams:null,name:"Katalogda bulunmayan yemek",suggestion:null) };
        var preview=await Preview(client,id,items);
        Assert.Equal(portion.GramWeight*0.5m/portion.SourceAmount,preview.Items[0].QuantityGrams);
        Assert.Equal(food.CaloriesKcal*preview.Items[0].QuantityGrams/100m,preview.Items[0].CaloriesKcal);
        Assert.Null(preview.Items[1].CaloriesKcal); Assert.True(preview.IsPartial); Assert.True(preview.RequiresUserConfirmation);
        Assert.Equal(1,preview.Nutrition.CaloriesKcal.MissingItemCount); Assert.Equal(0,preview.Nutrition.MealLogCount);
        await using var db=factory.Database(); Assert.Equal(0,await db.MealLogs.CountAsync()); Assert.Equal("completed",(await db.FoodAnalyses.SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task ExplicitConfirmationAtomicallyStoresUserCorrectionsAndNutritionSnapshots()
    {
        await using var factory=await Factory(); var owner=await Seed(factory); using var client=await Bearer(factory,owner.UserId);
        var id=await SeedAnalysis(factory,owner.ProfileId,FoodAnalysisMealTests.Analysis(FoodAnalysisMealTests.Suggestion("Menemen","mixed")));
        var food=await PortionFood(factory);
        var items=new[] { FoodAnalysisMealTests.Item(food.Id,37.125m,"Kullanıcının seçtiği besin",null),FoodAnalysisMealTests.Item(null,null,"Kullanıcının eklediği yemek",null) };
        using var post=await client.PostAsJsonAsync(Meals,Body(id,items)); Assert.Equal(HttpStatusCode.Created,post.StatusCode);
        var output=(await post.Content.ReadFromJsonAsync<MealLogResponse>())!; Assert.Equal(owner.ProfileId,output.ClientId);
        Assert.Equal(RecordSource.AiAssisted,output.Source); Assert.Equal(id,output.FoodAnalysisId);
        Assert.Equal(2,output.Items.Count); Assert.Equal(food.Id,output.Items[0].FoodItemId); Assert.Equal("Kullanıcının seçtiği besin",output.Items[0].DisplayName);
        Assert.Equal(food.CaloriesKcal*37.125m/100m,output.Items[0].CaloriesKcal); Assert.Null(output.Items[1].CaloriesKcal);
        Assert.All(output.Items,x=>Assert.True(x.IsEstimated));
        using var get=await client.GetAsync(post.Headers.Location); Assert.Equal(await post.Content.ReadAsStringAsync(),await get.Content.ReadAsStringAsync());
        var matches=await client.GetFromJsonAsync<FoodAnalysisMatchesResponse>(Analysis(id,"matches")); Assert.Equal(output.Id,matches!.MealLogId);
        await using var db=factory.Database(); Assert.Equal(1,await db.MealLogs.CountAsync()); Assert.Equal(2,await db.MealLogItems.CountAsync());
        Assert.Equal("completed",(await db.FoodAnalyses.SingleAsync()).Status); Assert.False(db.Database.HasPendingModelChanges());
        Assert.NotNull((await db.MealLogs.SingleAsync()).FoodAnalysisConfirmedAt);
    }

    [PostgresFact]
    public async Task MissingOrFalseConfirmationAndForgedMacrosCannotCreateMeals()
    {
        await using var factory=await Factory(); var owner=await Seed(factory); using var client=await Bearer(factory,owner.UserId);
        var id=await SeedAnalysis(factory,owner.ProfileId); var food=await PortionFood(factory);
        foreach (var confirmed in new bool?[] { null,false })
        { using var response=await client.PostAsJsonAsync(Meals,Body(id,[FoodAnalysisMealTests.Item(food.Id)],confirmed)); Assert.Equal(HttpStatusCode.UnprocessableEntity,response.StatusCode); }
        foreach (var field in new[] {"caloriesKcal","proteinGrams","carbsGrams","fatGrams"})
        {
            var body=JsonSerializer.SerializeToNode(Body(id,[FoodAnalysisMealTests.Item(food.Id)]),FoodAnalysisOutput.Json)!; body["items"]![0]![field]=999999;
            using var response=await client.PostAsJsonAsync(Meals,body); Assert.Equal(HttpStatusCode.UnprocessableEntity,response.StatusCode);
            Assert.Equal("catalog_nutrients_server_calculated",(await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString());
        }
        await using var db=factory.Database(); Assert.Equal(0,await db.MealLogs.CountAsync()); Assert.Equal(0,await db.MealLogItems.CountAsync());
    }

    [PostgresFact]
    public async Task OwnerAndStateChecksProtectMatchesPreviewAndConfirmation()
    {
        await using var factory=await Factory(); var one=await Seed(factory); var two=await Seed(factory);
        using var owner=await Bearer(factory,one.UserId); using var other=await Bearer(factory,two.UserId); using var anonymous=factory.Client(false);
        var id=await SeedAnalysis(factory,one.ProfileId);
        using var foreignMatches=await other.GetAsync(Analysis(id,"matches")); Assert.Equal(HttpStatusCode.NotFound,foreignMatches.StatusCode);
        using var foreignPreview=await other.PostAsJsonAsync(Analysis(id,"meal-preview"),new {items=new[] {FoodAnalysisMealTests.Item()}}); Assert.Equal(HttpStatusCode.NotFound,foreignPreview.StatusCode);
        using var foreignConfirm=await other.PostAsJsonAsync(Meals,Body(id,[FoodAnalysisMealTests.Item()])); Assert.Equal(HttpStatusCode.NotFound,foreignConfirm.StatusCode);
        using var noAuth=await anonymous.GetAsync(Analysis(id,"matches")); Assert.Equal(HttpStatusCode.Unauthorized,noAuth.StatusCode);
        owner.DefaultRequestHeaders.Add("X-Profile-Context","dietitian"); using var role=await owner.GetAsync(Analysis(id,"matches")); Assert.Equal(HttpStatusCode.Forbidden,role.StatusCode); owner.DefaultRequestHeaders.Remove("X-Profile-Context");
        owner.DefaultRequestHeaders.Add("Cookie","__Host-smart-nutrition-session=invalid"); using var mixed=await owner.GetAsync(Analysis(id,"matches")); Assert.Equal(HttpStatusCode.BadRequest,mixed.StatusCode); owner.DefaultRequestHeaders.Remove("Cookie");
        foreach (var status in new[] {"pending","processing","failed"})
        {
            var unfinished=await SeedAnalysis(factory,one.ProfileId,status:status);
            using var matches=await owner.GetAsync(Analysis(unfinished,"matches")); Assert.Equal(HttpStatusCode.Conflict,matches.StatusCode);
            using var preview=await owner.PostAsJsonAsync(Analysis(unfinished,"meal-preview"),new {items=new[] {FoodAnalysisMealTests.Item()}}); Assert.Equal(HttpStatusCode.Conflict,preview.StatusCode);
            using var confirm=await owner.PostAsJsonAsync(Meals,Body(unfinished,[FoodAnalysisMealTests.Item()])); Assert.Equal(HttpStatusCode.Conflict,confirm.StatusCode);
            // Release the active-client index before the next independently seeded state.
            await using var db=factory.Database(); await db.FoodAnalyses.Where(x=>x.Id==unfinished).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Status,"failed").SetProperty(x=>x.CompletedAt,DateTimeOffset.UtcNow).SetProperty(x=>x.ErrorCode,"synthetic_failure"));
        }
        var nonFood=FoodAnalysisMealTests.Analysis() with {ImageAssessment="non_food",Suggestions=[]};
        var nonFoodId=await SeedAnalysis(factory,one.ProfileId,nonFood); using var nonFoodConfirm=await owner.PostAsJsonAsync(Meals,Body(nonFoodId,[FoodAnalysisMealTests.Item()])); Assert.Equal(HttpStatusCode.Conflict,nonFoodConfirm.StatusCode);
        await using var check=factory.Database(); Assert.Equal(0,await check.MealLogs.CountAsync());
    }

    [PostgresFact]
    public async Task InvalidFoodPortionAndDuplicateComponentsAreRejectedBeforeWriting()
    {
        await using var factory=await Factory(); var actor=await Seed(factory); using var client=await Bearer(factory,actor.UserId);
        var id=await SeedAnalysis(factory,actor.ProfileId,FoodAnalysisMealTests.Analysis(FoodAnalysisMealTests.Suggestion("Menemen","mixed",["Yumurta"])));
        var food=await PortionFood(factory);
        foreach (var items in new[] {
            new[] {FoodAnalysisMealTests.Item(Guid.NewGuid())},
            new[] {new MealLogItemRequest {DisplayName="Katalog",IsEstimated=true,FoodItemId=food.Id,SourcePortionId="foreign-portion",PortionAmount=1}},
            new[] {FoodAnalysisMealTests.Item(null,name:"Menemen"),FoodAnalysisMealTests.Item(null,name:"Yumurta",suggestion:null)},
            new[] {FoodAnalysisMealTests.Item(food.Id),FoodAnalysisMealTests.Item(food.Id,name:"Diğer ad",suggestion:null)} })
        {
            using var preview=await client.PostAsJsonAsync(Analysis(id,"meal-preview"),new {items}); Assert.Equal(HttpStatusCode.UnprocessableEntity,preview.StatusCode);
            using var post=await client.PostAsJsonAsync(Meals,Body(id,items)); Assert.Equal(HttpStatusCode.UnprocessableEntity,post.StatusCode);
        }
        await using var db=factory.Database(); Assert.Equal(0,await db.MealLogs.CountAsync()); Assert.Equal(0,await db.MealLogItems.CountAsync());
    }

    [PostgresFact]
    public async Task ConcurrentConfirmationAndRetryAfterSoftDeleteCannotCreateASecondMeal()
    {
        await using var factory=await Factory(); var actor=await Seed(factory); using var client=await Bearer(factory,actor.UserId);
        var id=await SeedAnalysis(factory,actor.ProfileId); var food=await PortionFood(factory); var body=Body(id,[FoodAnalysisMealTests.Item(food.Id)]);
        var responses=await Task.WhenAll(client.PostAsJsonAsync(Meals,body),client.PostAsJsonAsync(Meals,body));
        try
        {
            var created=Assert.Single(responses,x=>x.StatusCode==HttpStatusCode.Created); var conflict=Assert.Single(responses,x=>x.StatusCode==HttpStatusCode.Conflict);
            Assert.Equal("food_analysis_already_confirmed",(await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString());
            var log=(await created.Content.ReadFromJsonAsync<MealLogResponse>())!;
            using var deleted=await client.DeleteAsync(Meals+"/"+log.Id); Assert.Equal(HttpStatusCode.NoContent,deleted.StatusCode);
            using var repeat=await client.PostAsJsonAsync(Meals,body); Assert.Equal(HttpStatusCode.Conflict,repeat.StatusCode);
            await using var db=factory.Database(); Assert.Equal(1,await db.MealLogs.IgnoreQueryFilters().CountAsync()); Assert.Equal(1,await db.MealLogItems.CountAsync());
        }
        finally {foreach(var response in responses)response.Dispose();}
    }

    [PostgresFact]
    public async Task FailureAfterDatabaseSaveRollsBackMealChildrenAndConfirmationEvidence()
    {
        var failure=new FailAfterSave(); await using var factory=await Factory(failure); var actor=await Seed(factory); using var client=await Bearer(factory,actor.UserId);
        var id=await SeedAnalysis(factory,actor.ProfileId); var food=await PortionFood(factory); var body=Body(id,[FoodAnalysisMealTests.Item(food.Id)]);
        failure.Armed=true; using var rejected=await client.PostAsJsonAsync(Meals,body); Assert.Equal(HttpStatusCode.InternalServerError,rejected.StatusCode); failure.Armed=false;
        await using(var db=factory.Database()) {Assert.Equal(0,await db.MealLogs.IgnoreQueryFilters().CountAsync()); Assert.Equal(0,await db.MealLogItems.CountAsync()); Assert.Equal("completed",(await db.FoodAnalyses.SingleAsync()).Status);}
        using var retry=await client.PostAsJsonAsync(Meals,body); Assert.Equal(HttpStatusCode.Created,retry.StatusCode);
    }

    [PostgresFact]
    public async Task CatalogueChangesDoNotRewriteHistoryAndMetadataPatchesPreserveTheSnapshot()
    {
        await using var factory=await Factory(); var actor=await Seed(factory); using var client=await Bearer(factory,actor.UserId);
        var id=await SeedAnalysis(factory,actor.ProfileId); var food=await PortionFood(factory);
        using var created=await client.PostAsJsonAsync(Meals,Body(id,[FoodAnalysisMealTests.Item(food.Id,25)])); var original=(await created.Content.ReadFromJsonAsync<MealLogResponse>())!;
        DateTimeOffset? confirmedAt;
        await using(var db=factory.Database()) confirmedAt=(await db.MealLogs.SingleAsync()).FoodAnalysisConfirmedAt;
        await using(var db=factory.Database()) await db.FoodItems.Where(x=>x.Id==food.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CaloriesKcal,1234m));
        var loaded=await client.GetFromJsonAsync<MealLogResponse>(Meals+"/"+original.Id); Assert.Equal(original.Items[0].CaloriesKcal,loaded!.Items[0].CaloriesKcal);
        using var note=await client.PatchAsJsonAsync(Meals+"/"+original.Id,new {note="Düzeltilmiş kullanıcı notu"}); Assert.Equal(HttpStatusCode.OK,note.StatusCode);
        var metadata=(await note.Content.ReadFromJsonAsync<MealLogResponse>())!; Assert.Equal(original.Items[0].Id,metadata.Items[0].Id); Assert.Equal(original.Items[0].CaloriesKcal,metadata.Items[0].CaloriesKcal);
        await using(var db=factory.Database()) Assert.Equal(confirmedAt,(await db.MealLogs.SingleAsync()).FoodAnalysisConfirmedAt);
        using var noConfirmation=await client.PatchAsJsonAsync(Meals+"/"+original.Id,new {items=new[] {FoodAnalysisMealTests.Item(food.Id,50)}}); Assert.Equal(HttpStatusCode.UnprocessableEntity,noConfirmation.StatusCode);
        using var changed=await client.PatchAsJsonAsync(Meals+"/"+original.Id,new {isConfirmed=true,items=new[] {FoodAnalysisMealTests.Item(food.Id,50,"Düzeltilmiş miktar")}}); Assert.Equal(HttpStatusCode.OK,changed.StatusCode);
        var revised=(await changed.Content.ReadFromJsonAsync<MealLogResponse>())!; Assert.Equal(617m,revised.Items[0].CaloriesKcal); Assert.NotEqual(original.Items[0].Id,revised.Items[0].Id); Assert.Equal(original.FoodAnalysisId,revised.FoodAnalysisId);
        using var remove=await client.PatchAsJsonAsync(Meals+"/"+original.Id,new {foodAnalysisId=(Guid?)null}); Assert.Equal(HttpStatusCode.UnprocessableEntity,remove.StatusCode);
    }

    [PostgresFact]
    public async Task DatabaseConstraintsProtectOwnershipReferenceAndUniqueConfirmation()
    {
        await using var factory=await Factory(); var one=await Seed(factory); var two=await Seed(factory); using var client=await Bearer(factory,one.UserId);
        var id=await SeedAnalysis(factory,one.ProfileId); var food=await PortionFood(factory);
        using var response=await client.PostAsJsonAsync(Meals,Body(id,[FoodAnalysisMealTests.Item(food.Id)])); var log=(await response.Content.ReadFromJsonAsync<MealLogResponse>())!;
        await using var db=factory.Database();
        var owner=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE meal_logs SET client_id={two.ProfileId} WHERE id={log.Id}")); Assert.Equal(PostgresErrorCodes.ForeignKeyViolation,owner.SqlState);
        var invalidFood=Guid.NewGuid(); var item=log.Items[0].Id;
        var missing=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE meal_log_items SET food_item_id={invalidFood} WHERE id={item}")); Assert.Equal(PostgresErrorCodes.ForeignKeyViolation,missing.SqlState);
        var state=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"UPDATE meal_logs SET source='manual' WHERE id={log.Id}")); Assert.Equal(PostgresErrorCodes.CheckViolation,state.SqlState);
        var delete=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM food_analyses WHERE id={id}")); Assert.Equal(PostgresErrorCodes.ForeignKeyViolation,delete.SqlState);
    }

    [PostgresFact]
    public async Task MigrationPreservesManualAndLaboratoryDataAndProtectsConfirmedHistoryOnRollback()
    {
        await using var factory=await Factory(); var actor=await Seed(factory); using var client=await Bearer(factory,actor.UserId);
        using var manual=await client.PostAsJsonAsync(Meals,new {mealType="lunch",consumedAt="2026-11-30T12:00:00Z",source="manual",items=new[] {new {displayName="Sentetik manuel yemek",isEstimated=false,caloriesKcal=12.3456789m}}}); Assert.Equal(HttpStatusCode.Created,manual.StatusCode);
        var original=(await manual.Content.ReadFromJsonAsync<MealLogResponse>())!;
        await using var db=factory.Database(); var now=DateTimeOffset.UtcNow; var lab=new LabReport {ClientId=actor.ProfileId,CreatedByUserId=actor.UserId,CreatedAt=now,UpdatedAt=now,LabName="Synthetic M10 laboratory"}; db.LabReports.Add(lab); await db.SaveChangesAsync();
        // The project catalogue must be removed before rolling back past it; the importer restores it afterwards.
        await db.FoodItemPortions.ExecuteDeleteAsync(); await db.FoodItems.ExecuteDeleteAsync();
        var migration=db.GetService<IMigrator>(); await migration.MigrateAsync("20261130103624_AddFoodAnalyses"); await migration.MigrateAsync();
        await new FoodCatalogImporter(db).ImportAsync();
        var loaded=await client.GetFromJsonAsync<MealLogResponse>(Meals+"/"+original.Id); Assert.Equal(12.3456789m,loaded!.Items[0].CaloriesKcal);
        Assert.Null((await db.MealLogs.SingleAsync()).FoodAnalysisConfirmedAt);
        Assert.Equal(lab.Id,(await db.LabReports.SingleAsync()).Id); var bundled=ProjectFoodCatalog.ReadBundled(); Assert.Equal(bundled.Count,await db.FoodItems.CountAsync()); Assert.Equal(bundled.Sum(x=>x.Portions.Count),await db.FoodItemPortions.CountAsync());
        var id=await SeedAnalysis(factory,actor.ProfileId); using var confirmed=await client.PostAsJsonAsync(Meals,Body(id,[FoodAnalysisMealTests.Item()])); Assert.Equal(HttpStatusCode.Created,confirmed.StatusCode);
        var error=await Assert.ThrowsAsync<PostgresException>(()=>migration.MigrateAsync("20261130103624_AddFoodAnalyses")); Assert.Equal(PostgresErrorCodes.CheckViolation,error.SqlState);
        Assert.Contains("20261130123952_AddFoodAnalysisMealConfirmation",await db.Database.GetAppliedMigrationsAsync()); Assert.Equal(2,await db.MealLogs.CountAsync());
    }

    [PostgresFact]
    public async Task ManualCrudPersonalTargetsAndDietitianDashboardAndMealPermissionsKeepWorking()
    {
        await using var factory=await Factory(sharing:true); var actor=await Seed(factory); var expert=await Seed(factory,true);
        using var owner=await Bearer(factory,actor.UserId); using var dietitian=await Bearer(factory,expert.UserId);
        var targetBefore=await owner.GetStringAsync("/api/v1/personal-nutrition-targets");
        using var relation=await owner.PostAsJsonAsync("/api/v1/dietitian-relationships",new {dietitianId=expert.ProfileId}); var relationshipId=(await relation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var accepted=await dietitian.PostAsync($"/api/v1/dietitian-relationships/{relationshipId}/accept",null); Assert.Equal(HttpStatusCode.OK,accepted.StatusCode);
        var dashboardBefore=await dietitian.GetStringAsync($"/api/v1/dietitian/clients/{actor.ProfileId}/dashboard");
        var id=await SeedAnalysis(factory,actor.ProfileId); var food=await PortionFood(factory);
        using var confirmed=await owner.PostAsJsonAsync(Meals,Body(id,[FoodAnalysisMealTests.Item(food.Id)])); Assert.Equal(HttpStatusCode.Created,confirmed.StatusCode);
        using var noGrant=await dietitian.GetAsync($"/api/v1/dietitian/clients/{actor.ProfileId}/meal-logs?page=1&pageSize=10"); Assert.Equal(HttpStatusCode.Forbidden,noGrant.StatusCode);
        using var grant=await owner.PostAsJsonAsync("/api/v1/data-sharing-permissions",new {relationshipId,category="meal_logs",isGranted=true}); Assert.Equal(HttpStatusCode.Created,grant.StatusCode);
        var permissionId=(await grant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var page=await dietitian.GetFromJsonAsync<JsonElement>($"/api/v1/dietitian/clients/{actor.ProfileId}/meal-logs?page=1&pageSize=10"); Assert.Equal(1,page.GetProperty("totalCount").GetInt32());
        AssertLegacyMealKeys(page.GetProperty("items")[0]);
        Assert.Equal("ai_assisted",page.GetProperty("items")[0].GetProperty("source").GetString());
        using var privateAnalysis=await dietitian.GetAsync(Analysis(id,"matches")); Assert.Equal(HttpStatusCode.Forbidden,privateAnalysis.StatusCode);
        using var revoke=await owner.PatchAsJsonAsync($"/api/v1/data-sharing-permissions/{permissionId}",new {isGranted=false}); Assert.Equal(HttpStatusCode.OK,revoke.StatusCode);
        using var revoked=await dietitian.GetAsync($"/api/v1/dietitian/clients/{actor.ProfileId}/meal-logs?page=1&pageSize=10"); Assert.Equal(HttpStatusCode.Forbidden,revoked.StatusCode);
        Assert.Equal(targetBefore,await owner.GetStringAsync("/api/v1/personal-nutrition-targets")); Assert.Equal(dashboardBefore,await dietitian.GetStringAsync($"/api/v1/dietitian/clients/{actor.ProfileId}/dashboard"));
    }

    private static async Task<RegistrationApiFactory> Factory(IInterceptor? interceptor=null,bool sharing=false)
    {var factory=await RegistrationApiFactory.CreateAsync(interceptor:interceptor,mealLogSharing:sharing); await using var db=factory.Database(); await new FoodCatalogImporter(db).ImportAsync(); return factory;}
    private static async Task<Actor> Seed(RegistrationApiFactory factory,bool expert=false)
    {
        await using var db=factory.Database(); var user=new User(Guid.NewGuid(),Guid.NewGuid().ToString("N")+"@EXAMPLE.TEST",expert?UserRole.Dietitian:UserRole.Client,"Synthetic M10 password",DateTimeOffset.UtcNow,new PasswordHasher<User>());
        Guid id;
        if(expert) {var profile=new DietitianProfile(user,"Synthetic M10 dietitian","Synthetic license"); db.Entry(profile).Property(x=>x.IsVerified).CurrentValue=true; id=profile.Id;}
        else {var profile=new ClientProfile(Guid.NewGuid(),user,"Synthetic M10 client"); id=profile.Id;}
        db.Users.Add(user); db.Entry(user).Property(x=>x.IsEmailVerified).CurrentValue=true; await db.SaveChangesAsync(); return new(user.Id,id);
    }
    private static async Task<Guid> SeedAnalysis(RegistrationApiFactory factory,Guid clientId,FoodAnalysisResult? result=null,string status="completed")
    {
        await using var db=factory.Database(); var now=DateTimeOffset.UtcNow; var row=new FoodAnalysis {ClientId=clientId,RequestId=Guid.NewGuid(),Status=status,CreatedAt=now,ExpiresAt=now.AddMinutes(2),
            CompletedAt=status is "completed" or "failed"?now:null,ImageSha256=new string('a',64),ImageWidth=128,ImageHeight=96,ModelVersion="gemini-3.5-flash-lite",
            ResultJson=status=="completed"?JsonSerializer.Serialize(new ValidatedFoodAnalysis(result??FoodAnalysisMealTests.Analysis(),[]),FoodAnalysisOutput.Json):null,ErrorCode=status=="failed"?"synthetic_failure":null};
        db.FoodAnalyses.Add(row); await db.SaveChangesAsync(); return row.Id;
    }
    private static async Task<HttpClient> Bearer(RegistrationApiFactory factory,Guid userId)
    {await using var db=factory.Database(); var user=await db.Users.SingleAsync(x=>x.Id==userId); var jwt=new JwtAccessTokenService(Options.Create(factory.Jwt.Options),TimeProvider.System).Issue(user); var client=factory.Client(false); client.DefaultRequestHeaders.Authorization=new("Bearer",jwt.AccessToken); return client;}
    private static async Task<FoodItem> PortionFood(RegistrationApiFactory factory)
    {await using var db=factory.Database(); return await db.FoodItems.AsNoTracking().Include(x=>x.Portions).OrderBy(x=>x.SourceFoodId).FirstAsync(x=>x.CaloriesKcal!=null && x.ProteinGrams!=null && x.Portions.Any());}
    private static CreateMealLogRequest Body(Guid analysisId,IReadOnlyList<MealLogItemRequest> items,bool? confirm=true) => new()
    {MealType=MealType.Lunch,ConsumedAt=new DateTimeOffset(2026,11,30,12,0,0,TimeSpan.Zero),Source=RecordSource.AiAssisted,FoodAnalysisId=analysisId,IsConfirmed=confirm,Items=items};
    private static async Task<FoodAnalysisMealPreviewResponse> Preview(HttpClient client,Guid id,IReadOnlyList<MealLogItemRequest> items)
    {using var response=await client.PostAsJsonAsync(Analysis(id,"meal-preview"),new {items}); response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<FoodAnalysisMealPreviewResponse>())!;}
    private static void AssertLegacyMealKeys(JsonElement row)
    {
        Assert.Equal(new[] {"clientId","consumedAt","createdAt","foodAnalysisId","id","items","mealType","note","source"},row.EnumerateObject().Select(x=>x.Name).Order().ToArray());
        foreach(var item in row.GetProperty("items").EnumerateArray())
            Assert.Equal(new[] {"caloriesKcal","carbsGrams","displayName","fatGrams","foodItemId","id","isEstimated","mealLogId","proteinGrams","quantityGrams","recipeId"},item.EnumerateObject().Select(x=>x.Name).Order().ToArray());
    }
    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        internal bool Armed;
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,int result,CancellationToken cancellationToken=default)
        {if(Armed)throw new InvalidOperationException("Synthetic M10 persistence failure."); return ValueTask.FromResult(result);}
    }
}
