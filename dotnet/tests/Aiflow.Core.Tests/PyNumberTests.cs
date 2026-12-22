using System.Globalization;

namespace Aiflow.Core.Tests;

/// <summary><c>round(x, n)</c> and <c>f"{x:.Nf}"</c> as Python does them: half to even on the exact binary value.</summary>
public sealed class PyNumberTests
{
    [Theory]
    [InlineData(0.5, 0, "0")]
    [InlineData(1.5, 0, "2")]
    [InlineData(2.5, 0, "2")]
    [InlineData(0.125, 2, "0.12")]  // an exact tie goes to the even digit
    [InlineData(0.375, 2, "0.38")]
    [InlineData(2.675, 2, "2.67")]  // below the tie in binary: 2.67499999…
    [InlineData(1.005, 2, "1.00")]
    [InlineData(0.05, 1, "0.1")]  // 0.05 is a little above the tie
    [InlineData(1234.5678, 1, "1234.6")]
    [InlineData(0.0, 2, "0.00")]
    [InlineData(-0.0, 1, "-0.0")]
    [InlineData(-0.04, 1, "-0.0")]
    [InlineData(-1.25, 1, "-1.2")]
    [InlineData(1e22, 0, "10000000000000000000000")]
    [InlineData(5e-324, 3, "0.000")]
    public void FixedIsTheExactHalfEvenText(double x, int digits, string expected) =>
        Assert.Equal(expected, ExactNumbers.Fixed(x, digits));

    [Fact]
    public void FixedPrintsSpecialValuesAsPythonDoes()
    {
        Assert.Equal("nan", ExactNumbers.Fixed(double.NaN, 1));
        Assert.Equal("inf", ExactNumbers.Fixed(double.PositiveInfinity, 1));
        Assert.Equal("-inf", ExactNumbers.Fixed(double.NegativeInfinity, 1));
    }

    [Theory]
    [InlineData(2.675, 2, 2.67)]
    [InlineData(0.125, 2, 0.12)]
    [InlineData(1.5, 0, 2.0)]
    [InlineData(2.5, 0, 2.0)]
    [InlineData(0.8333333, 2, 0.83)]
    [InlineData(12.34565, 4, 12.3456)]  // the binary value is 12.34564999…
    public void RoundGivesAFloat(double x, int digits, double expected) =>
        Assert.Equal(expected, ExactNumbers.Round(x, digits));

    [Fact]
    public void RoundKeepsNonFiniteValues()
    {
        Assert.True(double.IsNaN(ExactNumbers.Round(double.NaN, 2)));
        Assert.Equal(double.PositiveInfinity, ExactNumbers.Round(double.PositiveInfinity, 2));
    }

    [Theory]
    [InlineData(0.5, 0)]
    [InlineData(1.5, 2)]
    [InlineData(2.5, 2)]
    [InlineData(-0.5, 0)]
    [InlineData(-1.5, -2)]
    [InlineData(40.2, 40)]
    public void RoundIntGoesToTheEvenInteger(double x, long expected) => Assert.Equal(expected, ExactNumbers.RoundInt(x));

    [Fact]
    public void TheCurrentCultureDoesNotChangeTheText()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("1234.6", ExactNumbers.Fixed(1234.5678, 1));
            Assert.Equal(0.12, ExactNumbers.Round(0.125, 2));
            Assert.Equal(2.5, JsonRead.Float(System.Text.Json.Nodes.JsonValue.Create("2.5")));
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }
}
