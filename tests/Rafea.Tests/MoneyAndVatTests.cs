using Rafea.Shared.Money;
using Xunit;

namespace Rafea.Tests;

public class MoneyAndVatTests
{
    [Fact]
    public void ToPiasters_And_FormatEgp_UsesWesternDigits()
    {
        Assert.Equal(3800, MoneyHelper.ToPiasters(38.00m));
        Assert.Equal(12550, MoneyHelper.ToPiasters(125.5m));
        Assert.Equal("125.50 ج.م", MoneyHelper.FormatEgp(12550));
        Assert.Equal("0.75 ج.م", MoneyHelper.FormatEgp(75));
    }

    [Theory]
    [InlineData(11400, 14, 1400)]  // Exact 114.00 inclusive 14% => 14.00 tax
    [InlineData(22800, 14, 2800)]
    [InlineData(10000, 14, 1228)]  // 10000 * 14 / 114 = 1228.07 => 1228
    [InlineData(10000, 0, 0)]      // Exempt item
    public void ExtractVatInclusive_MatchesEgyptianTaxFormula(long lineTotal, decimal rate, long expectedTax)
    {
        Assert.Equal(expectedTax, MoneyHelper.ExtractVatInclusive(lineTotal, rate));
    }

    [Fact]
    public void ResolveHalfWholesale_ComputesMidpointWhenUnset()
    {
        var (autoPrice, isAuto) = MoneyHelper.ResolveHalfWholesale(3800, null, 3400);
        Assert.True(isAuto);
        Assert.Equal(3600, autoPrice);

        var (explicitPrice, isAutoExplicit) = MoneyHelper.ResolveHalfWholesale(3800, 3650, 3400);
        Assert.False(isAutoExplicit);
        Assert.Equal(3650, explicitPrice);
    }

    [Fact]
    public void CalculateLineTotal_HandlesWeighedQuantityAndDiscount()
    {
        // 0.750 kg × 320.00 EGP (32000 piasters) - 5.00 EGP discount = 235.00 EGP
        var total = MoneyHelper.CalculateLineTotal(0.750m, 32000, 500);
        Assert.Equal(23500, total);
    }
}
