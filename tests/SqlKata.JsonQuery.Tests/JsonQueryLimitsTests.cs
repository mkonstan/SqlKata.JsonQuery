using Xunit;

namespace SqlKata.JsonQuery.Tests;

public sealed class JsonQueryLimitsTests
{
    [Fact]
    public void Default_PinsTheCalibratedValues()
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
        Assert.Equal(30, limits.MaxFilterDepth);
        Assert.Equal(int.MaxValue, limits.MaxFilterConditions);
        Assert.Equal(int.MaxValue, limits.MaxInValues);
        Assert.Null(limits.MaxLimit);
    }

    [Fact]
    public void Initializer_OverridesOneKnobAndKeepsTheOtherDefaults()
    {
        var limits = new JsonQueryLimits { MaxInValues = 250 };

        Assert.Equal(250, limits.MaxInValues);
        Assert.Equal(65_536, limits.MaxJsonLength);
        Assert.Equal(8, limits.MaxFilterDepth);
        Assert.Equal(50, limits.MaxFilterConditions);
        Assert.Null(limits.MaxLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MaxJsonLength_RejectsValuesBelowOne(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new JsonQueryLimits { MaxJsonLength = value });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(31)]
    [InlineData(int.MaxValue)]
    public void MaxFilterDepth_RejectsValuesOutsideTheHardRange(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new JsonQueryLimits { MaxFilterDepth = value });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public void MaxFilterDepth_AcceptsTheRangeBoundaries(int value)
    {
        Assert.Equal(value, new JsonQueryLimits { MaxFilterDepth = value }.MaxFilterDepth);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MaxFilterConditions_RejectsValuesBelowOne(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new JsonQueryLimits { MaxFilterConditions = value });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MaxInValues_RejectsValuesBelowOne(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new JsonQueryLimits { MaxInValues = value });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MaxLimit_RejectsNonNullValuesBelowOne(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new JsonQueryLimits { MaxLimit = value });
    }

    [Fact]
    public void MaxLimit_AcceptsNullAndPositiveValues()
    {
        Assert.Null(new JsonQueryLimits { MaxLimit = null }.MaxLimit);
        Assert.Equal(1, new JsonQueryLimits { MaxLimit = 1 }.MaxLimit);
        Assert.Equal(int.MaxValue, new JsonQueryLimits { MaxLimit = int.MaxValue }.MaxLimit);
    }
}
