using System.Globalization;
using System.Text;

namespace PriceListImporter.Analysis;

/// <summary>
/// Parses the price formats suppliers actually send: "£1,234.50", "1.234,50 €", "EUR 12.50", "12,5", "(3.20)",
/// "1 234,50", "1'234.50". A single separator followed by exactly three digits is ambiguous ("1,234"), so the
/// column's decimal separator, worked out from its unambiguous values, decides.
/// </summary>
internal static class PriceParser
{
    private static readonly (string Token, string Code)[] Currencies =
    [
        ("£", "GBP"), ("€", "EUR"), ("$", "USD"), ("zł", "PLN"),
        ("GBP", "GBP"), ("EUR", "EUR"), ("USD", "USD"), ("PLN", "PLN"), ("CHF", "CHF"), ("SEK", "SEK"), ("NOK", "NOK"), ("DKK", "DKK"),
    ];

    /// <summary>Longer than any price: decimal holds 29 digits, and thousands separators, a currency and spaces add at most this much.</summary>
    private const int MaxPriceLength = 64;

    public static bool TryParse(Reading.Cell cell, char decimalSeparator, out decimal value, out string? currency)
    {
        currency = null;
        value = 0;
        if (cell.IsNumber)
        {
            return decimal.TryParse(cell.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        if (Normalise(cell.Text, out currency) is not { } text)
        {
            return false;
        }

        var negative = false;
        if (text.StartsWith('(') && text.EndsWith(')'))
        {
            (negative, text) = (true, text[1..^1]);
        }

        if (text.StartsWith('-') || text.EndsWith('-'))
        {
            (negative, text) = (true, text.Trim('-'));
        }

        if (text.Length == 0 || !text.All(c => char.IsAsciiDigit(c) || c is '.' or ',' or '\'') || !char.IsAsciiDigit(text[^1]))
        {
            return false;
        }

        var separator = DecimalSeparatorOf(text) ?? (Ambiguous(text) is { } only && only == decimalSeparator ? only : null);
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c))
            {
                builder.Append(c);
            }
            else if (c == separator)
            {
                builder.Append('.');
            }
        }

        if (!decimal.TryParse(builder.ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        value = negative ? -value : value;
        return true;
    }

    /// <summary>A currency named in a header such as "Trade Price (£)" or "Price EUR", or null.</summary>
    public static string? CurrencyIn(string header)
    {
        foreach (var (token, code) in Currencies)
        {
            var index = header.IndexOf(token, StringComparison.Ordinal); // codes in capitals only: "Europe" is not EUR
            if (index < 0)
            {
                continue;
            }

            var before = index == 0 || !char.IsLetter(header[index - 1]);
            var after = index + token.Length == header.Length || !char.IsLetter(header[index + token.Length]);
            if (before && after)
            {
                return code;
            }
        }

        return null;
    }

    /// <summary>The decimal separator a value shows unambiguously, or null if it shows none.</summary>
    internal static char? DecimalSeparatorOf(string text)
    {
        var lastDot = text.LastIndexOf('.');
        var lastComma = text.LastIndexOf(',');
        if (lastDot >= 0 && lastComma >= 0)
        {
            return lastDot > lastComma ? '.' : ','; // "1.234,50" or "1,234.50"
        }

        var position = Math.Max(lastDot, lastComma);
        if (position < 0)
        {
            return null;
        }

        var separator = text[position];
        if (text.Count(c => c == separator) > 1)
        {
            return null; // "1.234.567": thousands only
        }

        return text.Length - position - 1 == 3 ? null : separator; // "12,5" and "12.50" are clear; "1,234" is not
    }

    /// <summary>For values like "1,234": the single separator whose meaning depends on the column.</summary>
    private static char? Ambiguous(string text)
    {
        var separators = text.Where(c => c is '.' or ',').Distinct().ToList();
        return separators.Count == 1 && text.Count(c => c == separators[0]) == 1 ? separators[0] : null;
    }

    /// <summary>Strips spaces and the currency, returning null for text that cannot be a price.</summary>
    private static string? Normalise(string raw, out string? currency)
    {
        currency = null;
        var text = raw.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        foreach (var (token, code) in Currencies)
        {
            var index = text.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && (index == 0 || index + token.Length == text.Length || !char.IsAsciiLetter(token[0])))
            {
                currency = code;
                text = text.Remove(index, token.Length);
                break;
            }
        }

        // Spaces, non-breaking spaces and thin spaces are thousands separators in "1 234,50".
        text = new string(text.Where(c => !char.IsWhiteSpace(c) && c != '\u202F').ToArray());
        return text.Length == 0 ? null : text;
    }
}
