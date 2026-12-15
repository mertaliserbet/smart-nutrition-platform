using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using SmartNutrition.Api.Data.Migrations;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Tests;

public sealed class FoodCatalogTests
{
    [Theory]
    [InlineData("ÇİĞ SÜT", "cig sut")]
    [InlineData("I İ ı i", "i i i i")]
    [InlineData("şöğüş, yeşil-biber", "sogus yesil biber")]
    public void SearchNormalizesTurkishWithoutWildcardOperators(string input, string expected) => Assert.Equal(expected, FoodItemText.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("?page=1")]
    [InlineData("?page=0&pageSize=20")]
    [InlineData("?page=1&pageSize=101")]
    [InlineData("?page=2147483647&pageSize=100")]
    [InlineData("?page=1&page=2&pageSize=20")]
    [InlineData("?page=1&pageSize=20&q=")]
    [InlineData("?page=1&pageSize=20&q=%25")]
    [InlineData("?page=1&pageSize=20&preparation=boiled")]
    [InlineData("?page=1&pageSize=20&clientId=other")]
    public void QueryRejectsUnknownDuplicateEmptyAndUnboundedInputs(string input)
    {
        var request = new DefaultHttpContext().Request; request.QueryString = new QueryString(input);
        Assert.Throws<ResourceOperationException>(() => FoodItemQuery.Read(request));
    }

    [Fact]
    public void QueryAcceptsReadyToEatPreparation()
    {
        var request = new DefaultHttpContext().Request; request.QueryString = new QueryString("?page=1&pageSize=20&preparation=ready");
        Assert.Equal("ready", FoodItemQuery.Read(request).Preparation);
    }

    [Fact]
    public void MigrationOnlyAddsCatalogTablesAndGuardsNonemptyRollback()
    {
        var migration = new AddFoodCatalog();
        Assert.Equal(new[] { "food_item_portions", "food_items" }, migration.UpOperations.OfType<CreateTableOperation>().Select(x => x.Name).Order().ToArray());
        Assert.All(migration.UpOperations, x => Assert.True(x is CreateTableOperation or CreateIndexOperation));
        var rollback = Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql;
        Assert.Contains("LOCK TABLE food_items, food_item_portions IN ACCESS EXCLUSIVE MODE;", rollback);
        Assert.True(rollback.IndexOf("LOCK TABLE", StringComparison.Ordinal) < rollback.IndexOf("IF EXISTS", StringComparison.Ordinal));
    }

    [Fact]
    public void ProjectCatalogMigrationRetiresExistingRowsAndRefusesRollbackOverProjectRecords()
    {
        var migration = new ReplaceUsdaCatalogWithProjectFoods();
        var active = Assert.Single(migration.UpOperations.OfType<AddColumnOperation>(), x => x.Name == "is_active");
        Assert.Equal(false, active.DefaultValue); Assert.False(active.IsNullable);
        Assert.DoesNotContain(migration.UpOperations, x => x is DropTableOperation or DropColumnOperation or DeleteDataOperation);
        var rollback = Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql;
        Assert.Contains("data_source <> 'usda'", rollback); Assert.Contains("ERRCODE = '23514'", rollback);
    }
}
