using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQueryLimitsTests
{
    [Fact]
    public void Default_PinsTheDocumentedValues()
    {
        var limits = JsonQueryLimits.Default;

        Assert.Equal(65_536, limits.MaxJsonLength);
        Assert.Equal(8, limits.MaxFilterDepth);
        Assert.Equal(50, limits.MaxFilterConditions);
        Assert.Equal(100, limits.MaxInValues);
        Assert.Null(limits.MaxLimit);
    }

    [Fact]
    public void None_PinsEveryLimitAtItsMaximum()
    {
        var limits = JsonQueryLimits.None;

        Assert.Equal(int.MaxValue, limits.MaxJsonLength);
        Assert.Equal(JsonQueryLimits.MaxSupportedFilterDepth, limits.MaxFilterDepth);
        Assert.Equal(30, JsonQueryLimits.MaxSupportedFilterDepth);
        Assert.Equal(int.MaxValue, limits.MaxFilterConditions);
        Assert.Equal(int.MaxValue, limits.MaxInValues);
        Assert.Null(limits.MaxLimit);
    }

    [Fact]
    public void SingleOverride_StartsFromDefaults()
    {
        var limits = new JsonQueryLimits { MaxInValues = 250 };

        Assert.Equal(250, limits.MaxInValues);
        Assert.Equal(JsonQueryLimits.Default.MaxJsonLength, limits.MaxJsonLength);
        Assert.Equal(JsonQueryLimits.Default.MaxFilterDepth, limits.MaxFilterDepth);
        Assert.Equal(JsonQueryLimits.Default.MaxFilterConditions, limits.MaxFilterConditions);
        Assert.Null(limits.MaxLimit);
    }

    [Fact]
    public void MaxFilterDepth_AcceptsZeroAndTheSupportedCeiling()
    {
        Assert.Equal(0, new JsonQueryLimits { MaxFilterDepth = 0 }.MaxFilterDepth);
        Assert.Equal(30, new JsonQueryLimits { MaxFilterDepth = 30 }.MaxFilterDepth);
    }

    [Fact]
    public void MaxLimit_AcceptsNullAndPositiveValues()
    {
        Assert.Null(new JsonQueryLimits { MaxLimit = null }.MaxLimit);
        Assert.Equal(1, new JsonQueryLimits { MaxLimit = 1 }.MaxLimit);
        Assert.Equal(int.MaxValue, new JsonQueryLimits { MaxLimit = int.MaxValue }.MaxLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveConfiguredValues_AreProgrammerErrors(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JsonQueryLimits { MaxJsonLength = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JsonQueryLimits { MaxFilterConditions = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JsonQueryLimits { MaxInValues = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JsonQueryLimits { MaxLimit = value });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(31)]
    public void FilterDepthOutsideTheSupportedRange_IsAProgrammerError(int depth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JsonQueryLimits { MaxFilterDepth = depth });
    }
}
