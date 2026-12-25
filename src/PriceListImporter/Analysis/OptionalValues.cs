using System.Globalization;
using PriceListImporter.Reading;

namespace PriceListImporter.Analysis;

/// <summary>Parses the optional fields. Each returns false for a value that is present but unreadable, so it can be reported as a warning.</summary>
internal static class OptionalValues
{
    /// <summary>"10", "Pack of 10", "10 pcs", "x10", "100/box": exactly one whole number, at least 1.</summary>
    public static bool TryParsePackSize(Cell cell, out int? value)
    {
        value = null;
        var text = cell.Text.Trim();
        if (cell.IsNumber)
        {
            if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number == decimal.Truncate(number) && number is >= 1 and <= int.MaxValue)
            {
                value = (int)number;
                return true;
            }

            return false;
        }

        int? found = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                continue;
            }

            var start = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            // A decimal ("2.5") or a second number ("1 x 10") makes the pack size ambiguous.
            if (found is not null || (i < text.Length - 1 && text[i] is '.' or ',' && char.IsAsciiDigit(text[i + 1])))
            {
                return false;
            }

            if (!int.TryParse(text.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
            {
                return false;
            }

            found = n;
        }

        value = found;
        return found is not null;
    }

    /// <summary>
    /// A GTIN: EAN-8, UPC-A (12), EAN-13 or GTIN-14 digits, spaces and hyphens ignored, with a valid check digit. An Excel number
    /// cell loses a UPC's leading zeros, so 9 to 11 digits from a number cell are padded back to 12.
    /// </summary>
    public static bool TryParseBarcode(Cell cell, out string? gtin)
    {
        gtin = null;
        if (cell.Text.Length > 40)
        {
            return false; // 14 digits at most, even with spaces or hyphens between groups
        }

        string digits;
        if (cell.IsNumber)
        {
            if (!decimal.TryParse(cell.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < 0 || number != decimal.Truncate(number))
            {
                return false;
            }

            digits = number.ToString("0", CultureInfo.InvariantCulture);
            if (digits.Length is >= 9 and <= 11)
            {
                digits = digits.PadLeft(12, '0');
            }
        }
        else
        {
            var text = cell.Text.Trim();
            if (!text.All(c => char.IsAsciiDigit(c) || c is ' ' or '-'))
            {
                return false;
            }

            digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        }

        if (digits.Length is not (8 or 12 or 13 or 14) || digits.All(c => c == '0') || !HasValidCheckDigit(digits))
        {
            return false;
        }

        gtin = digits;
        return true;
    }

    /// <summary>GS1 check digit: weights 3 and 1 alternate from the digit next to the check digit, leftwards.</summary>
    internal static bool HasValidCheckDigit(string digits)
    {
        var sum = 0;
        for (var i = digits.Length - 2; i >= 0; i--)
        {
            var weight = (digits.Length - 2 - i) % 2 == 0 ? 3 : 1;
            sum += (digits[i] - '0') * weight;
        }

        return (10 - (sum % 10)) % 10 == digits[^1] - '0';
    }

    /// <summary>
    /// A rate as a fraction: "20%" and "20" are 0.2, "0.2" (a fraction, or an Excel percentage cell) is 0.2, "Zero", "Z" and "Exempt" are 0.
    /// Letter codes for a non-zero rate ("S", "Standard", "R", "Reduced") give null without a warning: the rate itself is not in the file.
    /// </summary>
    public static bool TryParseVatRate(Cell cell, out decimal? rate)
    {
        rate = null;
        var text = cell.Text.Trim();
        switch (text.ToUpperInvariant())
        {
            case "Z" or "ZERO" or "ZERO RATED" or "E" or "EX" or "EXEMPT" or "NIL":
                rate = 0;
                return true;
            case "S" or "STD" or "STANDARD" or "R" or "REDUCED":
                return true;
        }

        var percent = !cell.IsNumber && text.EndsWith('%');
        var number = percent ? text[..^1] : text;
        if (!PriceParser.TryParse(cell with { Text = number }, '.', out var value, out var currency) || currency is not null || value < 0)
        {
            return false;
        }

        var fraction = percent || value >= 1 ? value / 100 : value;
        if (fraction > 1)
        {
            return false;
        }

        rate = fraction;
        return true;
    }
}
