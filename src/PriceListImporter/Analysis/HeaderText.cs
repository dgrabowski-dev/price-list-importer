namespace PriceListImporter.Analysis;

internal static class HeaderText
{
    /// <summary>"Part No." → "partno"; "Unit Price (£)" → "unitprice".</summary>
    public static string Normalise(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Words of a header, for partial matches: "Trade Price GBP" contains "trade price".</summary>
    public static string[] Words(string text) =>
        text.ToLowerInvariant().Split([' ', '_', '-', '.', '/', '(', ')', ':', '\t'], StringSplitOptions.RemoveEmptyEntries);
}
