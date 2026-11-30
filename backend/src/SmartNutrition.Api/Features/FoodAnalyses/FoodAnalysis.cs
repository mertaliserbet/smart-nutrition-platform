using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Features.Auth;

namespace SmartNutrition.Api.Features.FoodAnalyses;

public sealed class FoodAnalysis
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid ClientId { get; internal set; }
    public Guid RequestId { get; internal set; }
    public string Status { get; internal set; } = "pending";
    public DateTimeOffset CreatedAt { get; internal set; }
    public DateTimeOffset ExpiresAt { get; internal set; }
    public DateTimeOffset? CompletedAt { get; internal set; }
    public string ModelVersion { get; internal set; } = "";
    public string PromptVersion { get; internal set; } = FoodAnalysisOutput.PromptVersion;
    public string ImageSha256 { get; internal set; } = "";
    public int ImageWidth { get; internal set; }
    public int ImageHeight { get; internal set; }
    public string? ResultJson { get; internal set; }
    public string? ErrorCode { get; internal set; }
    public int? ProviderStatusCode { get; internal set; }

    internal static void Configure(ModelBuilder builder)
    {
        var rows = builder.Entity<FoodAnalysis>();
        rows.ToTable("food_analyses", table =>
        {
            table.HasCheckConstraint("ck_food_analyses_state", "status IN ('pending','processing','completed','failed')");
            table.HasCheckConstraint("ck_food_analyses_result", "(status IN ('pending','processing') AND completed_at IS NULL AND result IS NULL AND error_code IS NULL) OR (status = 'completed' AND completed_at IS NOT NULL AND result IS NOT NULL AND error_code IS NULL) OR (status = 'failed' AND completed_at IS NOT NULL AND result IS NULL AND error_code IS NOT NULL)");
            table.HasCheckConstraint("ck_food_analyses_time", "expires_at > created_at AND (completed_at IS NULL OR completed_at >= created_at)");
            table.HasCheckConstraint("ck_food_analyses_image", "image_sha256 ~ '^[0-9a-f]{64}$' AND image_width BETWEEN 1 AND 1600 AND image_height BETWEEN 1 AND 1600");
            table.HasCheckConstraint("ck_food_analyses_provider_status", "provider_status_code IS NULL OR (status = 'failed' AND provider_status_code BETWEEN 400 AND 599)");
        });
        rows.HasKey(x => x.Id).HasName("pk_food_analyses");
        rows.HasAlternateKey(x => new { x.Id, x.ClientId }).HasName("ak_food_analyses_id_client_id");
        rows.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        rows.Property(x => x.ClientId).HasColumnName("client_id");
        rows.Property(x => x.RequestId).HasColumnName("request_id");
        rows.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        rows.Property(x => x.CreatedAt).HasColumnName("created_at");
        rows.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        rows.Property(x => x.CompletedAt).HasColumnName("completed_at");
        rows.Property(x => x.ModelVersion).HasColumnName("model_version").HasMaxLength(100).IsRequired();
        rows.Property(x => x.PromptVersion).HasColumnName("prompt_version").HasMaxLength(100).IsRequired();
        rows.Property(x => x.ImageSha256).HasColumnName("image_sha256").HasMaxLength(64).IsRequired();
        rows.Property(x => x.ImageWidth).HasColumnName("image_width");
        rows.Property(x => x.ImageHeight).HasColumnName("image_height");
        rows.Property(x => x.ResultJson).HasColumnName("result").HasColumnType("jsonb");
        rows.Property(x => x.ErrorCode).HasColumnName("error_code").HasMaxLength(80);
        rows.Property(x => x.ProviderStatusCode).HasColumnName("provider_status_code");
        rows.HasOne<ClientProfile>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_food_analyses_client_id");
        rows.HasIndex(x => new { x.ClientId, x.RequestId }).IsUnique().HasDatabaseName("ux_food_analyses_request");
        rows.HasIndex(x => x.ClientId).IsUnique().HasFilter("status IN ('pending','processing')").HasDatabaseName("ux_food_analyses_active_client");
        rows.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_food_analyses_created_at");
        rows.HasIndex(x => new { x.ClientId, x.CreatedAt }).HasDatabaseName("ix_food_analyses_client_created_at");
    }
}

public sealed record FoodAnalysisAcceptedResponse(Guid Id, string Status);
public sealed record FoodAnalysisAlternative(string DisplayName, string Reason);
public sealed record FoodAnalysisPortionRange(decimal Low, decimal High);
public sealed record FoodAnalysisSuggestion(string DisplayName, decimal? Confidence, decimal? QuantityGrams,
    FoodAnalysisPortionRange? PortionRangeGrams, string PortionBasis, string PortionEvidence, string Preparation,
    FoodAnalysisAlternative[] Alternatives, string[] Uncertainties, string[] VisibleComponents);
public sealed record FoodAnalysisResult(string ImageAssessment, string ImageQuality, FoodAnalysisSuggestion[] Suggestions,
    string[] Limitations, bool RequiresUserReview);
public sealed record FoodAnalysisResponse(Guid Id, string Status, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt,
    string ModelVersion, string PromptVersion, string? ImageAssessment, string? ImageQuality,
    FoodAnalysisSuggestion[] Suggestions, string[] Limitations, string[] ValidationWarnings,
    string? ErrorCode, int? ProviderStatusCode, bool RequiresUserReview);
