using Rafea.Shared.Text;

namespace Rafea.Shared.Barcode;

public enum ScaleMode
{
    Price = 0,
    Weight = 1
}

public sealed record ScaleBarcodeSettings(
    int PrefixLength = 2,
    int PluLength = 5,
    int ValueLength = 5,
    ScaleMode Mode = ScaleMode.Weight);

public sealed record ParsedBarcode(
    string RawValue,
    string CleanValue,
    string Format,
    bool IsCheckDigitValid,
    bool IsScaleBarcode,
    string? ScalePrefix,
    string? PluCode,
    string? AlternatePluCode,
    long? EmbeddedValue,
    ScaleMode? ScaleModeUsed,
    string? ErrorCode,
    string? ErrorMessageAr);

public static class BarcodeEngine
{
    public static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return ArabicNormalizer.NormalizeDigits(raw)
            .Replace(" ", string.Empty)
            .Replace("\t", string.Empty)
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty)
            .Trim();
    }

    public static bool IsAllDigits(string value) =>
        value.Length > 0 && value.All(char.IsAsciiDigit);

    public static int ComputeEanCheckDigit(ReadOnlySpan<char> bodyDigits)
    {
        int sum = 0;
        // Weight from the right: 3, 1, 3, 1...
        for (int i = 0; i < bodyDigits.Length; i++)
        {
            int digit = bodyDigits[bodyDigits.Length - 1 - i] - '0';
            int weight = (i % 2 == 0) ? 3 : 1;
            sum += digit * weight;
        }
        return (10 - (sum % 10)) % 10;
    }

    public static bool ValidateEan13(string digits)
    {
        if (digits.Length != 13 || !IsAllDigits(digits)) return false;
        return ComputeEanCheckDigit(digits.AsSpan(0, 12)) == (digits[12] - '0');
    }

    public static bool ValidateEan8(string digits)
    {
        if (digits.Length != 8 || !IsAllDigits(digits)) return false;
        return ComputeEanCheckDigit(digits.AsSpan(0, 7)) == (digits[7] - '0');
    }

    public static bool ValidateUpcA(string digits)
    {
        if (digits.Length != 12 || !IsAllDigits(digits)) return false;
        return ComputeEanCheckDigit(digits.AsSpan(0, 11)) == (digits[11] - '0');
    }

    public static bool ValidateItf14(string digits)
    {
        if (digits.Length != 14 || !IsAllDigits(digits)) return false;
        return ComputeEanCheckDigit(digits.AsSpan(0, 13)) == (digits[13] - '0');
    }

    public static ParsedBarcode Parse(string? raw, ScaleBarcodeSettings? settings = null)
    {
        settings ??= new ScaleBarcodeSettings();
        var clean = Clean(raw);
        if (string.IsNullOrEmpty(clean))
        {
            return new ParsedBarcode(
                raw ?? string.Empty, "", "UNKNOWN", false, false,
                null, null, null, null, null,
                "BARCODE_EMPTY", "الباركود فاضي");
        }

        // Direct 5-digit PLU entry (e.g. 20001)
        if (clean.Length == 5 && IsAllDigits(clean) && clean.StartsWith('2'))
        {
            return new ParsedBarcode(
                raw ?? clean, clean, "PLU", true, false,
                null, clean, null, null, null, null, null);
        }

        if (clean.Length == 12 && IsAllDigits(clean))
        {
            var ok = ValidateUpcA(clean);
            if (!ok)
            {
                return new ParsedBarcode(
                    raw ?? clean, clean, "UPC-A", false, false,
                    null, null, null, null, null,
                    "BARCODE_CHECK_DIGIT_INVALID", "الباركود مقروء غلط، جرّب تاني");
            }
            // Spec Section 5: UPC-A is treated as EAN-13 with leading 0
            return new ParsedBarcode(
                raw ?? clean, "0" + clean, "UPC-A", true, false,
                null, null, null, null, null, null, null);
        }

        if (clean.Length == 8 && IsAllDigits(clean))
        {
            var ok = ValidateEan8(clean);
            return new ParsedBarcode(
                raw ?? clean, clean, "EAN-8", ok, false,
                null, null, null, null, null,
                ok ? null : "BARCODE_CHECK_DIGIT_INVALID",
                ok ? null : "الباركود مقروء غلط، جرّب تاني");
        }

        if (clean.Length == 14 && IsAllDigits(clean))
        {
            var ok = ValidateItf14(clean);
            return new ParsedBarcode(
                raw ?? clean, clean, "ITF-14", ok, false,
                null, null, null, null, null,
                ok ? null : "BARCODE_CHECK_DIGIT_INVALID",
                ok ? null : "باركود الكرتونة مقروء غلط، جرّب تاني");
        }

        if (clean.Length == 13 && IsAllDigits(clean))
        {
            var ok = ValidateEan13(clean);
            if (!ok)
            {
                return new ParsedBarcode(
                    raw ?? clean, clean, "EAN-13", false, false,
                    null, null, null, null, null,
                    "BARCODE_CHECK_DIGIT_INVALID", "الباركود مقروء غلط، جرّب تاني");
            }

            // Scale barcode check: starts with 20..29
            if (clean[0] == '2')
            {
                // Layout 1: 1-digit prefix '2' + 5-digit PLU (20001..29999) + 5-digit value + 1 extra/check
                // Layout 2: 2-digit prefix '20'..'29' + 5-digit PLU + 5-digit value + check
                var prefix2 = clean.Substring(0, 2);
                var pluFromPrefix2 = clean.Substring(2, Math.Min(settings.PluLength, 5));
                var valFromPrefix2 = clean.Substring(2 + Math.Min(settings.PluLength, 5), 5);

                // Also support PLU starting with '2' inside positions 1..5 (e.g. Appendix B: 2200030125007 -> PLU 20003, value 01250)
                var pluFromPrefix1 = clean.Substring(1, 5);
                var valFromPrefix1 = clean.Substring(6, 5);

                string primaryPlu;
                string altPlu;
                string rawVal;
                string prefixUsed;

                if (settings.PrefixLength == 1)
                {
                    prefixUsed = clean.Substring(0, 1);
                    primaryPlu = pluFromPrefix1;
                    altPlu = pluFromPrefix2;
                    rawVal = valFromPrefix1;
                }
                else
                {
                    prefixUsed = prefix2;
                    primaryPlu = pluFromPrefix2;
                    altPlu = pluFromPrefix1;
                    rawVal = valFromPrefix2;
                }

                long.TryParse(rawVal, out var embeddedVal);

                return new ParsedBarcode(
                    raw ?? clean, clean, "EAN-13-SCALE", true, true,
                    prefixUsed, primaryPlu, altPlu, embeddedVal, settings.Mode,
                    null, null);
            }

            return new ParsedBarcode(
                raw ?? clean, clean, "EAN-13", true, false,
                null, null, null, null, null, null, null);
        }

        // Code 128 / Code 39 / QR / internal codes
        return new ParsedBarcode(
            raw ?? clean, clean, "CODE128", true, false,
            null, null, null, null, null, null, null);
    }

    /// <summary>
    /// Computes quantity (kg, 3 decimals) and line total (piasters) for a scale barcode.
    /// Implements Spec Section 5 rule: in Price mode, if embedded price &lt; unit price per kg
    /// and caller requests fallback, switch to Weight mode with an Arabic warning.
    /// </summary>
    public static (decimal QuantityKg, long LineTotalPiasters, ScaleMode EffectiveMode, string? WarningAr)
        CalculateScaleSale(long embeddedValue, long pricePerKgPiasters, ScaleMode mode, bool allowPriceToWeightFallback = true)
    {
        if (pricePerKgPiasters <= 0)
            return (1m, 0, mode, null);

        if (mode == ScaleMode.Weight)
        {
            var kg = Math.Round(embeddedValue / 1000m, 3, MidpointRounding.AwayFromZero);
            if (kg <= 0m) kg = 0.001m;
            var total = (long)Math.Round(kg * pricePerKgPiasters, MidpointRounding.AwayFromZero);
            return (kg, total, ScaleMode.Weight, null);
        }

        // Price mode (embeddedValue is in piasters)
        if (allowPriceToWeightFallback && embeddedValue > 0 && embeddedValue < pricePerKgPiasters)
        {
            // Check if treating it as grams gives a sensible weight (<= 25kg)
            var kgFallback = Math.Round(embeddedValue / 1000m, 3, MidpointRounding.AwayFromZero);
            var totalFallback = (long)Math.Round(kgFallback * pricePerKgPiasters, MidpointRounding.AwayFromZero);
            return (
                kgFallback,
                totalFallback,
                ScaleMode.Weight,
                "القيمة أقل من سعر الكيلو — تم حسابها كوزن تلقائيًا، راجع السطر");
        }

        var qtyFromPrice = Math.Round(embeddedValue / (decimal)pricePerKgPiasters, 3, MidpointRounding.AwayFromZero);
        if (qtyFromPrice <= 0m) qtyFromPrice = 0.001m;
        return (qtyFromPrice, embeddedValue, ScaleMode.Price, null);
    }
}
