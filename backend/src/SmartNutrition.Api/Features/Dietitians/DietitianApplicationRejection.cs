using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Features.Auth;

namespace SmartNutrition.Api.Features.Dietitians;

// Kept apart from DietitianProfile so a rejected application stays for audit and older schemas keep their shape.
public sealed class DietitianApplicationRejection
{
    private DietitianApplicationRejection() { }
    internal DietitianApplicationRejection(Guid dietitianProfileId, Guid rejectedByUserId, string reason, DateTimeOffset rejectedAt)
    { DietitianProfileId = dietitianProfileId; RejectedByUserId = rejectedByUserId; Reason = reason; RejectedAt = rejectedAt; }
    public Guid DietitianProfileId { get; private set; }
    public Guid RejectedByUserId { get; private set; }
    public string Reason { get; private set; } = null!;
    public DateTimeOffset RejectedAt { get; private set; }

    internal static void Configure(ModelBuilder builder)
    {
        var rejection = builder.Entity<DietitianApplicationRejection>();
        rejection.ToTable("dietitian_application_rejections", table =>
            table.HasCheckConstraint("ck_dietitian_application_rejections_reason", "char_length(btrim(reason)) BETWEEN 1 AND 1000"));
        rejection.HasKey(x => x.DietitianProfileId).HasName("pk_dietitian_application_rejections");
        rejection.Property(x => x.DietitianProfileId).HasColumnName("dietitian_profile_id").ValueGeneratedNever();
        rejection.Property(x => x.RejectedByUserId).HasColumnName("rejected_by_user_id");
        rejection.Property(x => x.Reason).HasColumnName("reason").IsRequired();
        rejection.Property(x => x.RejectedAt).HasColumnName("rejected_at");
        rejection.HasOne<DietitianProfile>().WithOne().HasForeignKey<DietitianApplicationRejection>(x => x.DietitianProfileId)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_dietitian_application_rejections_dietitian_profiles");
        rejection.HasOne<User>().WithMany().HasForeignKey(x => x.RejectedByUserId)
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_dietitian_application_rejections_users_rejected_by");
        rejection.HasIndex(x => x.RejectedByUserId).HasDatabaseName("ix_dietitian_application_rejections_rejected_by_user_id");
    }
}
