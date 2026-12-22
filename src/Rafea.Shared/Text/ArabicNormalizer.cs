using System.Text;

namespace Rafea.Shared.Text;

public static class ArabicNormalizer
{
    public static string NormalizeDigits(string? input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch is >= '\u0660' and <= '\u0669')
                sb.Append((char)('0' + (ch - '\u0660')));
            else if (ch is >= '\u06F0' and <= '\u06F9')
                sb.Append((char)('0' + (ch - '\u06F0')));
            else if (ch is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\uFEFF')
                continue;
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Normalizes Arabic text for typo-tolerant search:
    /// أ/إ/آ/ٱ -> ا, ة -> ه, ى -> ي, removes tashkeel and tatweel, converts digits to Western 0-9.
    /// </summary>
    public static string NormalizeForSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var digits = NormalizeDigits(input).Trim().ToLowerInvariant();
        var sb = new StringBuilder(digits.Length);
        bool prevSpace = false;

        foreach (var ch in digits)
        {
            // Skip tashkeel & tatweel
            if (ch is >= '\u064B' and <= '\u065F' or '\u0670' or '\u0640')
                continue;

            var mapped = ch switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                _ => ch
            };

            if (char.IsWhiteSpace(mapped))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(mapped);
                prevSpace = false;
            }
        }

        return sb.ToString().Trim();
    }
}
