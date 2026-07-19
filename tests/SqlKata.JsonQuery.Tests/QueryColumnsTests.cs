using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class QueryColumnsTests
{
    [Fact]
    public void Build_PreservesDeclarationOrderAndTypes()
    {
        var columns = QueryColumns.CreateBuilder()
            .Text("Account_Code")
            .Number("Market_Value")
            .Date("Position_Date")
            .Bool("Is_Active")
            .Build();

        Assert.Equal(
            ["Account_Code", "Market_Value", "Position_Date", "Is_Active"],
            columns.Ordered.Select(column => column.Name));
        Assert.Equal(
            [QueryColumnType.Text, QueryColumnType.Number, QueryColumnType.Date, QueryColumnType.Bool],
            columns.Ordered.Select(column => column.Type));
        Assert.All(
            columns.Ordered,
            column => Assert.Equal(QueryCapability.All, column.Capabilities));
    }

    [Fact]
    public void Build_PreservesExplicitCapabilities()
    {
        var capabilities = QueryCapability.Select | QueryCapability.Group | QueryCapability.Sort;

        var columns = QueryColumns.CreateBuilder()
            .Text("Sector", capabilities)
            .Build();

        Assert.Equal(capabilities, Assert.Single(columns.Ordered).Capabilities);
    }

    [Fact]
    public void BuiltContract_IsASnapshotOfTheBuilder()
    {
        var builder = QueryColumns.CreateBuilder().Text("first_col");
        var first = builder.Build();

        builder.Number("second_col");
        var second = builder.Build();

        Assert.Single(first.Ordered);
        Assert.Equal(2, second.Ordered.Count);
    }

    [Fact]
    public void Build_RequiresAtLeastOneColumn()
    {
        Assert.Throws<InvalidOperationException>(() => QueryColumns.CreateBuilder().Build());
    }

    [Theory]
    [InlineData("")]
    [InlineData("1column")]
    [InlineData("schema.column")]
    [InlineData("column-name")]
    [InlineData("column name")]
    [InlineData("cafe_é")]
    public void ColumnName_MustBeABareAsciiIdentifier(string name)
    {
        Assert.Throws<ArgumentException>(() => QueryColumns.CreateBuilder().Text(name));
    }

    [Fact]
    public void ColumnNames_MustBeUniqueIgnoringCase()
    {
        var builder = QueryColumns.CreateBuilder().Text("Account_Code");

        Assert.Throws<ArgumentException>(() => builder.Number("account_code"));
    }

    [Fact]
    public void NullColumnName_IsAProgrammerError()
    {
        Assert.Throws<ArgumentNullException>(() => QueryColumns.CreateBuilder().Text(null!));
    }

    [Theory]
    [InlineData(QueryCapability.None)]
    [InlineData((QueryCapability)(1 << 20))]
    public void Capabilities_MustContainOnlySupportedOperations(QueryCapability capabilities)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => QueryColumns.CreateBuilder().Text("Account_Code", capabilities));
    }
}
