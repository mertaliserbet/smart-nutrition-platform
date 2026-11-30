using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Infrastructure;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.FoodAnalyses;

[ApiController, Route("api/v1/food-analyses")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FoodAnalysesController(FoodAnalysisService analyses, RelationshipAccessService access,
    FoodImageNormalizer normalizer, FoodAnalysisUploadCapacity capacity, IOptions<FoodAnalysisOptions> options) : ControllerBase
{
    private async Task<ProfileIdentity> Actor(CancellationToken token)
    {
        if (Request.Cookies.ContainsKey(WebSessionAuthentication.CookieName)) throw new ResourceOperationException(400);
        var actor = await access.RequireAsync(User, token, Request);
        if (actor.Role != UserRole.Client || actor.ClientId is null) throw new ResourceOperationException(403);
        return actor;
    }

    [HttpPost, Consumes("multipart/form-data"), RequestSizeLimit(FoodImageUpload.MaxRequestBytes), FoodAnalysisDisableFormBinding]
    [ProducesResponseType<FoodAnalysisAcceptedResponse>(202)]
    public async Task<IActionResult> Create(CancellationToken token)
    {
        var actor = await Actor(token);
        if (Request.Query.Count != 0 || Request.Headers["Idempotency-Key"].Count != 1 ||
            !Guid.TryParseExact(Request.Headers["Idempotency-Key"], "D", out var requestId) || requestId == Guid.Empty)
            return BadRequest(ApiErrors.Create(HttpContext, 400));
        if (!options.Value.Enabled) throw new ResourceOperationException(503);
        using var slot = await capacity.Acquire(token);
        var upload = await FoodImageUpload.ReadAsync(Request, token);
        NormalizedFoodImage? image = null;
        try
        {
            image = await normalizer.NormalizeAsync(upload.Bytes, token);
            var result = await analyses.CreateAsync(actor, requestId, image, token);
            return Accepted("/api/v1/food-analyses/" + result.Id, result);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(upload.Bytes);
            if (image is not null) CryptographicOperations.ZeroMemory(image.Bytes);
        }
    }

    [HttpGet("{analysisId}"), ProducesResponseType<FoodAnalysisResponse>(200)]
    public async Task<IActionResult> Get(Guid analysisId, CancellationToken token)
    {
        var actor = await Actor(token);
        if (Request.Query.Count != 0 || HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            return BadRequest(ApiErrors.Create(HttpContext, 400));
        return Ok(await analyses.GetAsync(actor.ClientId!.Value, analysisId, token));
    }
}
