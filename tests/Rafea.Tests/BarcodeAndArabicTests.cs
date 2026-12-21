using Rafea.Shared.Barcode;
using Rafea.Shared.Text;
using Xunit;

namespace Rafea.Tests;

public class BarcodeAndArabicTests
{
    [Fact]
    public void ValidEan13_Passes()
    {
        var parsed = BarcodeEngine.Parse("6223000680391");
        Assert.True(parsed.IsCheckDigitValid);
        Assert.Equal("EAN-13", parsed.Format);
        Assert.False(parsed.IsScaleBarcode);
        Assert.Null(parsed.ErrorCode);
    }

    [Fact]
    public void InvalidEan13_CheckDigit_IsRejected()
    {
        var parsed = BarcodeEngine.Parse("6223000680399");
        Assert.False(parsed.IsCheckDigitValid);
        Assert.Equal("BARCODE_CHECK_DIGIT_INVALID", parsed.ErrorCode);
    }

    [Fact]
    public void ArabicIndicDigits_AreCleanedToWesternDigits()
    {
        var parsed = BarcodeEngine.Parse("٦٢٢٣٠٠٠٦٨٠٣٩١");
        Assert.True(parsed.IsCheckDigitValid);
        Assert.Equal("6223000680391", parsed.CleanValue);
    }

    [Fact]
    public void Ean8_UpcA_Itf14_Code128_AreParsedCorrectly()
    {
        Assert.True(BarcodeEngine.Parse("12345670").IsCheckDigitValid);
        Assert.Equal("EAN-8", BarcodeEngine.Parse("12345670").Format);

        var upc = BarcodeEngine.Parse("036000291452");
        Assert.True(upc.IsCheckDigitValid);
        Assert.Equal("UPC-A", upc.Format);
        Assert.Equal("0036000291452", upc.CleanValue);

        var itf = BarcodeEngine.Parse("16223000680398");
        Assert.True(itf.IsCheckDigitValid);
        Assert.Equal("ITF-14", itf.Format);

        var c128 = BarcodeEngine.Parse("ABC-123456");
        Assert.True(c128.IsCheckDigitValid);
        Assert.Equal("CODE128", c128.Format);
    }

    [Fact]
    public void ScaleBarcode_WeightMode_ExtractsPluAndGrams()
    {
        var settings = new ScaleBarcodeSettings(PrefixLength: 1, PluLength: 5, ValueLength: 5, Mode: ScaleMode.Weight);
        var parsed = BarcodeEngine.Parse("2200030125003", settings);

        Assert.True(parsed.IsCheckDigitValid);
        Assert.True(parsed.IsScaleBarcode);
        Assert.Equal("20003", parsed.PluCode);
        Assert.Equal(1250, parsed.EmbeddedValue);

        var (qtyKg, total, effectiveMode, warning) =
            BarcodeEngine.CalculateScaleSale(parsed.EmbeddedValue!.Value, 38000, ScaleMode.Weight);

        Assert.Equal(1.250m, qtyKg);
        Assert.Equal(47500, total); // 1.250 × 380.00 = 475.00 EGP
        Assert.Equal(ScaleMode.Weight, effectiveMode);
        Assert.Null(warning);
    }

    [Fact]
    public void ScaleBarcode_PriceMode_CalculatesQty_AndFallsBackWhenBelowKgPrice()
    {
        // Price mode (without fallback): 190.00 EGP of meat at 380.00 EGP/kg => 0.500 kg
        var (qty, total, mode, warning) = BarcodeEngine.CalculateScaleSale(
            19000, 38000, ScaleMode.Price, allowPriceToWeightFallback: false);
        Assert.Equal(0.500m, qty);
        Assert.Equal(19000, total);
        Assert.Equal(ScaleMode.Price, mode);
        Assert.Null(warning);

        // Fallback rule (Section 5 #3): embedded value (1250) < price/kg (38000) => switch to weight with warning
        var (fbQty, fbTotal, fbMode, fbWarning) = BarcodeEngine.CalculateScaleSale(1250, 38000, ScaleMode.Price);
        Assert.Equal(1.250m, fbQty);
        Assert.Equal(47500, fbTotal);
        Assert.Equal(ScaleMode.Weight, fbMode);
        Assert.NotNull(fbWarning);
    }

    [Fact]
    public void ArabicNormalizer_ToleratesCommonSpellingVariations()
    {
        Assert.Equal(
            ArabicNormalizer.NormalizeForSearch("أرز مصري"),
            ArabicNormalizer.NormalizeForSearch("ارز مصري"));
        Assert.Equal(
            ArabicNormalizer.NormalizeForSearch("جبنة رومي"),
            ArabicNormalizer.NormalizeForSearch("جبنه رومي"));
        Assert.Equal(
            ArabicNormalizer.NormalizeForSearch("مستشفى"),
            ArabicNormalizer.NormalizeForSearch("مستشفي"));
        Assert.Equal(
            ArabicNormalizer.NormalizeForSearch("سُكَّرٌ أَبْيَضُ"),
            ArabicNormalizer.NormalizeForSearch("سكر ابيض"));
    }
}
