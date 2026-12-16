namespace SmartNutrition.Api.Infrastructure;

internal static class ApiErrors
{
    public static object Create(HttpContext context, int statusCode, string? codeOverride = null)
    {
        var (code, message) = statusCode switch
        {
            400 => ("invalid_request", "The request is invalid."),
            401 => ("unauthenticated", "Authentication is required."),
            403 => ("forbidden", "Access is not permitted."),
            404 => ("not_found", "The resource was not found."),
            409 => ("conflict", "The request conflicts with the current state."),
            412 => ("precondition_failed", "The request no longer matches the current state."),
            413 => ("payload_too_large", "The payload is too large."),
            415 => ("unsupported_media_type", "The media type is not supported."),
            422 => ("validation_failed", "The request could not be validated."),
            429 => ("rate_limited", "Too many requests."),
            >= 500 => ("internal_error", "An unexpected error occurred."),
            _ => ("invalid_request", "The request could not be processed.")
        };

        if (statusCode == 409 && codeOverride == "active_nutrition_plan_conflict")
            (code, message) = (codeOverride, "An active nutrition plan already exists.");
        if (statusCode == 409 && codeOverride == "active_relationship_conflict")
            (code, message) = (codeOverride, "The client already has an active dietitian relationship.");
        if (statusCode == 422 && codeOverride == "lab_image_quality_too_low")
            (code, message) = (codeOverride, "The image is too blurry or too small to read. Take a sharper photo or upload the PDF.");
        if (statusCode == 422 && codeOverride == "lab_document_active_content")
            (code, message) = (codeOverride, "The PDF contains scripts, attachments or forms. Upload a plain PDF or a photo of the report.");
        if (statusCode == 429 && codeOverride == "lab_upload_daily_limit")
            (code, message) = (codeOverride, "The daily lab document upload limit was reached. Try again tomorrow.");
        if (codeOverride is not null && SmartNutrition.Api.Features.HealthData.HealthDataErrors.Messages.TryGetValue(codeOverride, out var healthMessage))
            (code, message) = (codeOverride, healthMessage);
        if (codeOverride is not null && SmartNutrition.Api.Features.FoodAnalyses.FoodAnalysisMealErrors.Messages.TryGetValue(codeOverride, out var foodMessage))
            (code, message) = (codeOverride, foodMessage);
        return new { error = new { code, message }, requestId = context.TraceIdentifier };
    }

    public static Task WriteAsync(HttpContext context, int statusCode, string? codeOverride = null)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(Create(context, statusCode, codeOverride));
    }
}
