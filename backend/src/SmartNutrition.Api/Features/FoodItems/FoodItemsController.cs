using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Infrastructure;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.FoodItems;

[ApiController, Route("api/v1/food-items")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian,admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FoodItemsController(AppDbContext database, RelationshipAccessService access, CurrentUserService users) : ControllerBase
{
    private async Task RequireAccess(CancellationToken token)
    {
        if (User.FindFirst("role")?.Value == "admin")
        {
            if (Request.Headers.ContainsKey("X-Profile-Context")) throw new ResourceOperationException(400);
            if (await users.GetAsync(User, token) is null) throw new ResourceOperationException(401);
            return; // CurrentUserService requires a current MFA-verified admin web session.
        }
        var actor = await access.RequireAsync(User, token, Request);
        if (actor.Role == UserRole.Client && actor.ClientId is null) throw new ResourceOperationException(403);
    }

    [HttpGet, ProducesResponseType<PagedResponse<FoodItemResponse>>(200)]
    public async Task<IActionResult> List(CancellationToken token)
    {
        NoBody(); var input = FoodItemQuery.Read(Request);
        await RequireAccess(token);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var query = database.Set<FoodItem>().AsNoTracking().Where(x => x.IsActive);
        if (input.Preparation is not null) query = query.Where(x => x.Preparation == input.Preparation);
        foreach (var term in input.Terms)
        {
            var pattern = "%" + term + "%";
            query = query.Where(x => EF.Functions.Like(x.SearchText, pattern));
        }
        var count = await query.CountAsync(token);
        var rows = await query.Include(x => x.Portions).OrderBy(x => x.NormalizedName).ThenBy(x => x.Id)
            .Skip((input.Page - 1) * input.PageSize).Take(input.PageSize).ToListAsync(token);
        return Ok(new PagedResponse<FoodItemResponse>(rows.Select(FoodItemResponse.From).ToArray(), count));
    }

    [HttpGet("{foodItemId:guid}"), ProducesResponseType<FoodItemResponse>(200)]
    public async Task<IActionResult> Get(Guid foodItemId, CancellationToken token)
    {
        NoBody();
        if (Request.Query.Count != 0) return BadRequest(ApiErrors.Create(HttpContext, 400));
        await RequireAccess(token);
        var row = await database.Set<FoodItem>().AsNoTracking().Include(x => x.Portions)
            .SingleOrDefaultAsync(x => x.Id == foodItemId, token) ?? throw new ResourceOperationException(404);
        return Ok(FoodItemResponse.From(row));
    }

    private void NoBody()
    {
        if (HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            throw new ResourceOperationException(400);
    }
}
