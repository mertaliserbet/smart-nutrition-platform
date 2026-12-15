using Microsoft.EntityFrameworkCore;

namespace SmartNutrition.Api.Features.FoodItems;

// A source/version-specific catalogue record: a project ingredient, a project standard-recipe dish,
// or a retired USDA row kept only for existing meals and plans. It is not a consumption record.
public sealed class FoodItem
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public string Name { get; internal set; } = "";
    public string OriginalName { get; internal set; } = "";
    public string[] Aliases { get; internal set; } = [];
    public string Preparation { get; internal set; } = "unknown";
    public string PreparationDescription { get; internal set; } = "";
    public decimal ServingBasisGrams { get; internal set; } = 100;
    public decimal? CaloriesKcal { get; internal set; }
    public decimal? ProteinGrams { get; internal set; }
    public decimal? CarbsGrams { get; internal set; }
    public decimal? FatGrams { get; internal set; }
    public string DataSource { get; internal set; } = ProjectFoodCatalog.DataSource;
    public string SourceFoodId { get; internal set; } = "";
    public string SourceDataType { get; internal set; } = "";
    public string SourceVersion { get; internal set; } = "";
    public string SourceUrl { get; internal set; } = "";
    public string SourceArchiveSha256 { get; internal set; } = "";
    public string License { get; internal set; } = "";
    public string LicenseUrl { get; internal set; } = "";
    public string NutrientMappingJson { get; internal set; } = "{}";
    public string SourceRecordJson { get; internal set; } = "{}";
    public string SourceRecordSha256 { get; internal set; } = "";
    public string NormalizedName { get; internal set; } = "";
    public string SearchText { get; internal set; } = "";
    // Icon category of project records; null for the retired USDA rows.
    public string? Category { get; internal set; }
    // Retired rows stay for existing meals and plans but are left out of search and photo matching.
    public bool IsActive { get; internal set; } = true;
    public List<FoodItemPortion> Portions { get; internal set; } = [];

    internal static void Configure(ModelBuilder builder)
    {
        var rows = builder.Entity<FoodItem>();
        rows.ToTable("food_items", table =>
        {
            table.HasCheckConstraint("ck_food_items_basis", "serving_basis_grams = 100");
            foreach (var column in new[] { "calories_kcal", "protein_grams", "carbs_grams", "fat_grams" })
                table.HasCheckConstraint("ck_food_items_" + column, $"{column} IS NULL OR ({column} >= 0 AND {column} < 'Infinity'::numeric)");
            table.HasCheckConstraint("ck_food_items_preparation", "preparation IN ('raw','cooked','ready','unknown')");
            table.HasCheckConstraint("ck_food_items_source", "length(btrim(source_food_id)) > 0 AND length(btrim(source_version)) > 0 AND (" +
                "(data_source = 'usda' AND source_data_type IN ('Foundation','SR Legacy') AND NOT is_active AND category IS NULL) OR " +
                "(data_source = 'project' AND source_data_type IN ('ingredient','dish') AND preparation IN ('raw','cooked','ready') AND category IS NOT NULL AND category ~ '^[a-z]+(-[a-z]+)*$'))");
            table.HasCheckConstraint("ck_food_items_names", "length(btrim(name)) > 0 AND length(btrim(original_name)) > 0 AND length(btrim(normalized_name)) > 0 AND length(btrim(search_text)) > 0");
            table.HasCheckConstraint("ck_food_items_hashes", "source_record_sha256 ~ '^[0-9a-f]{64}$' AND source_archive_sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_food_items_aliases", "cardinality(aliases) <= 100 AND array_position(aliases, NULL) IS NULL");
        });
        rows.HasKey(x => x.Id).HasName("pk_food_items");
        rows.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        rows.Property(x => x.Name).HasColumnName("name").HasMaxLength(2000).IsRequired();
        rows.Property(x => x.OriginalName).HasColumnName("original_name").HasMaxLength(2000).IsRequired();
        rows.Property(x => x.Aliases).HasColumnName("aliases").HasColumnType("text[]").IsRequired();
        rows.Property(x => x.Preparation).HasColumnName("preparation").IsRequired();
        rows.Property(x => x.PreparationDescription).HasColumnName("preparation_description").IsRequired();
        rows.Property(x => x.ServingBasisGrams).HasColumnName("serving_basis_grams").HasColumnType("numeric");
        rows.Property(x => x.CaloriesKcal).HasColumnName("calories_kcal").HasColumnType("numeric");
        rows.Property(x => x.ProteinGrams).HasColumnName("protein_grams").HasColumnType("numeric");
        rows.Property(x => x.CarbsGrams).HasColumnName("carbs_grams").HasColumnType("numeric");
        rows.Property(x => x.FatGrams).HasColumnName("fat_grams").HasColumnType("numeric");
        rows.Property(x => x.DataSource).HasColumnName("data_source").IsRequired();
        rows.Property(x => x.SourceFoodId).HasColumnName("source_food_id").IsRequired();
        rows.Property(x => x.SourceDataType).HasColumnName("source_data_type").IsRequired();
        rows.Property(x => x.SourceVersion).HasColumnName("source_version").IsRequired();
        rows.Property(x => x.SourceUrl).HasColumnName("source_url").IsRequired();
        rows.Property(x => x.SourceArchiveSha256).HasColumnName("source_archive_sha256").IsRequired();
        rows.Property(x => x.License).HasColumnName("license").IsRequired();
        rows.Property(x => x.LicenseUrl).HasColumnName("license_url").IsRequired();
        rows.Property(x => x.NutrientMappingJson).HasColumnName("nutrient_mapping").HasColumnType("jsonb").IsRequired();
        rows.Property(x => x.SourceRecordJson).HasColumnName("source_record").HasColumnType("jsonb").IsRequired();
        rows.Property(x => x.SourceRecordSha256).HasColumnName("source_record_sha256").IsRequired();
        rows.Property(x => x.NormalizedName).HasColumnName("normalized_name").UseCollation("C").IsRequired();
        rows.Property(x => x.SearchText).HasColumnName("search_text").UseCollation("C").IsRequired();
        rows.HasIndex(x => new { x.DataSource, x.SourceDataType, x.SourceVersion, x.SourceFoodId }).IsUnique().HasDatabaseName("ux_food_items_source_identity");
        rows.Property(x => x.Category).HasColumnName("category").HasMaxLength(40);
        rows.Property(x => x.IsActive).HasColumnName("is_active");
        rows.HasIndex(x => new { x.NormalizedName, x.Id }).HasDatabaseName("ix_food_items_name_id");
        // At most one active version of a record; older versions stay for meals that already use them.
        rows.HasIndex(x => new { x.DataSource, x.SourceFoodId }).IsUnique().HasFilter("is_active").HasDatabaseName("ux_food_items_active_record");

        var portions = builder.Entity<FoodItemPortion>();
        portions.ToTable("food_item_portions", table =>
        {
            table.HasCheckConstraint("ck_food_item_portions_amount", "source_amount > 0 AND source_amount < 'Infinity'::numeric AND gram_weight > 0 AND gram_weight < 'Infinity'::numeric");
            table.HasCheckConstraint("ck_food_item_portions_labels", "length(btrim(source_portion_id)) > 0 AND length(btrim(label)) > 0");
        });
        portions.HasKey(x => x.Id).HasName("pk_food_item_portions");
        portions.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        portions.Property(x => x.FoodItemId).HasColumnName("food_item_id");
        portions.Property(x => x.SourcePortionId).HasColumnName("source_portion_id").IsRequired();
        portions.Property(x => x.Label).HasColumnName("label").HasMaxLength(2000).IsRequired();
        portions.Property(x => x.SourceAmount).HasColumnName("source_amount").HasColumnType("numeric");
        portions.Property(x => x.GramWeight).HasColumnName("gram_weight").HasColumnType("numeric");
        portions.Property(x => x.SourcePortionJson).HasColumnName("source_portion").HasColumnType("jsonb").IsRequired();
        portions.HasIndex(x => new { x.FoodItemId, x.SourcePortionId }).IsUnique().HasDatabaseName("ux_food_item_portions_source_identity");
        portions.HasOne<FoodItem>().WithMany(x => x.Portions).HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_food_item_portions_food_item_id");
    }
}

public sealed class FoodItemPortion
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid FoodItemId { get; internal set; }
    public string SourcePortionId { get; internal set; } = "";
    public string Label { get; internal set; } = "";
    public decimal SourceAmount { get; internal set; }
    public decimal GramWeight { get; internal set; }
    public string SourcePortionJson { get; internal set; } = "{}";
}
