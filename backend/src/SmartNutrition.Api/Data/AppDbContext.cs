using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Features.NutritionPlans;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.WaterLogs;
using SmartNutrition.Api.Features.PersonalNutritionTargets;
using SmartNutrition.Api.Features.BodyMeasurements;
using SmartNutrition.Api.Features.ClientTasks;
using SmartNutrition.Api.Features.HealthData;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.FoodAnalyses;

namespace SmartNutrition.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<LabReport> LabReports => Set<LabReport>();
    public DbSet<LabReportDocument> LabReportDocuments => Set<LabReportDocument>();
    public DbSet<LabReportShare> LabReportShares => Set<LabReportShare>();
    public DbSet<LabReportVersion> LabReportVersions => Set<LabReportVersion>();
    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    public DbSet<LabResult> LabResults => Set<LabResult>();
    public DbSet<LabProcessingJob> LabProcessingJobs => Set<LabProcessingJob>();
    public DbSet<LabReportVerification> LabReportVerifications => Set<LabReportVerification>();
    public DbSet<LabInsight> LabInsights => Set<LabInsight>();
    public DbSet<ClientProfile> ClientProfiles => Set<ClientProfile>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<DietitianProfile> DietitianProfiles => Set<DietitianProfile>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<DietitianApplicationRejection> DietitianApplicationRejections => Set<DietitianApplicationRejection>();
    public DbSet<DietitianClientRelationship> DietitianClientRelationships => Set<DietitianClientRelationship>();
    public DbSet<DataSharingPermission> DataSharingPermissions => Set<DataSharingPermission>();
    public DbSet<NutritionPlan> NutritionPlans => Set<NutritionPlan>();
    public DbSet<NutritionPlanVersion> NutritionPlanVersions => Set<NutritionPlanVersion>();
    public DbSet<MealLog> MealLogs => Set<MealLog>();
    public DbSet<MealLogItem> MealLogItems => Set<MealLogItem>();
    public DbSet<MealLogComment> MealLogComments => Set<MealLogComment>();
    public DbSet<WaterLog> WaterLogs => Set<WaterLog>();
    public DbSet<PersonalNutritionTarget> PersonalNutritionTargets => Set<PersonalNutritionTarget>();
    public DbSet<BodyMeasurement> BodyMeasurements => Set<BodyMeasurement>();
    public DbSet<ClientTask> ClientTasks => Set<ClientTask>();
    public DbSet<ClientTaskVersion> ClientTaskVersions => Set<ClientTaskVersion>();
    public DbSet<WearableConnection> WearableConnections => Set<WearableConnection>();
    public DbSet<WearableRecord> WearableRecords => Set<WearableRecord>();
    public DbSet<HealthMetricSample> HealthMetricSamples => Set<HealthMetricSample>();
    public DbSet<ActivityLog> ActivityLogs => Set<ActivityLog>();
    public DbSet<WearableSyncBatch> WearableSyncBatches => Set<WearableSyncBatch>();
    public DbSet<FoodItem> FoodItems => Set<FoodItem>();
    public DbSet<FoodItemPortion> FoodItemPortions => Set<FoodItemPortion>();
    public DbSet<FoodAnalysis> FoodAnalyses => Set<FoodAnalysis>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        AuthModelConfiguration.Configure(modelBuilder);
        AuthSession.Configure(modelBuilder);
        RefreshToken.Configure(modelBuilder);
        DietitianProfile.Configure(modelBuilder);
        AuditEvent.Configure(modelBuilder);
        DietitianApplicationRejection.Configure(modelBuilder);
        DietitianClientRelationship.Configure(modelBuilder);
        DataSharingPermission.Configure(modelBuilder);
        NutritionPlan.Configure(modelBuilder);
        NutritionPlanTemplate.Configure(modelBuilder);
        NutritionPlanVersion.Configure(modelBuilder);
        MealLogMapping.Configure(modelBuilder);
        MealLogComment.Configure(modelBuilder);
        WaterLog.Configure(modelBuilder);
        PersonalNutritionTarget.Configure(modelBuilder);
        BodyMeasurement.Configure(modelBuilder);
        ClientTask.Configure(modelBuilder);
        ClientTaskVersion.Configure(modelBuilder);
        HealthDataModel.Configure(modelBuilder);
        LabReportModel.Configure(modelBuilder);
        LabAnalysisModel.Configure(modelBuilder);
        FoodItem.Configure(modelBuilder);
        FoodAnalysis.Configure(modelBuilder);
    }
}
