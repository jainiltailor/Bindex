using Bindex.Core.Model;

namespace Bindex.Core.Tests;

public class ConfidenceTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void AcceptsValuesBetweenZeroAndOne(double value)
    {
        var confidence = new Confidence(value);

        Assert.Equal(value, confidence.Value);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void RejectsValuesOutsideRange(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Confidence(value));
    }

    [Fact]
    public void MeetsIsTrueAtOrAboveThreshold()
    {
        var threshold = new Confidence(0.9);

        Assert.True(new Confidence(0.9).Meets(threshold));
        Assert.True(Confidence.Certain.Meets(threshold));
        Assert.False(new Confidence(0.89).Meets(threshold));
    }

    [Fact]
    public void OrdersByValue()
    {
        Assert.True(new Confidence(0.2) < new Confidence(0.8));
        Assert.True(Confidence.Certain > Confidence.None);
    }

    [Fact]
    public void FormatsWithTwoDecimals()
    {
        Assert.Equal("0.95", new Confidence(0.95).ToString());
    }
}
