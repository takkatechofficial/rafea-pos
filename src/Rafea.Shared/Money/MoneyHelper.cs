using System.Globalization;

namespace Rafea.Shared.Money;

public static class MoneyHelper
{
    public static long ToPiasters(decimal egp) =>
        (long)Math.Round(egp * 100m, MidpointRounding.AwayFromZero);

    public static decimal ToEgp(long piasters) =>
        piasters / 100m;

    public static string FormatNumber(long piasters) =>
        ToEgp(piasters).ToString("0.00", CultureInfo.InvariantCulture);

    public static string FormatEgp(long piasters) =>
        $"{FormatNumber(piasters)} ج.م";

    /// <summary>
    /// Section 11 exact Egyptian VAT inclusive extraction:
    /// Tax = (LineTotal * Rate) / (100 + Rate), rounded to nearest piaster.
    /// </summary>
    public static long ExtractVatInclusive(long lineTotalPiasters, decimal ratePercent)
    {
        if (lineTotalPiasters <= 0 || ratePercent <= 0m) return 0;
        var raw = lineTotalPiasters * ratePercent / (100m + ratePercent);
        return (long)Math.Round(raw, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Section 2 (م٧): Half-wholesale auto-derived price if not explicitly set.
    /// </summary>
    public static (long PricePiasters, bool IsAutoDerived) ResolveHalfWholesale(
        long retailPiasters,
        long? explicitHalfPiasters,
        long? wholesalePiasters)
    {
        if (explicitHalfPiasters is > 0)
            return (explicitHalfPiasters.Value, false);

        var ws = wholesalePiasters is > 0 ? wholesalePiasters.Value : retailPiasters;
        var mid = (long)Math.Round((retailPiasters + ws) / 2.0, MidpointRounding.AwayFromZero);
        return (mid, true);
    }

    public static long CalculateLineTotal(decimal quantity, long unitPricePiasters, long discountPiasters = 0)
    {
        var gross = (long)Math.Round(quantity * unitPricePiasters, MidpointRounding.AwayFromZero);
        return Math.Max(0, gross - Math.Max(0, discountPiasters));
    }

    public static string FormatQuantity(decimal qty, bool isWeighed)
    {
        if (isWeighed)
            return qty.ToString("0.###", CultureInfo.InvariantCulture);
        return qty % 1m == 0m
            ? ((int)qty).ToString(CultureInfo.InvariantCulture)
            : qty.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
