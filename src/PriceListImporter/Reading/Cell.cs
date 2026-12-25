namespace PriceListImporter.Reading;

/// <summary>One cell as read from the file. <see cref="IsNumber"/> is true for XLSX numeric cells, whose text is invariant.</summary>
internal readonly record struct Cell(string Text, bool IsNumber = false)
{
    public static readonly Cell Empty = new(string.Empty);

    public bool IsBlank => string.IsNullOrWhiteSpace(Text);
}

/// <summary>A row with its 1-based number in the source, so problems point at the row the supplier sees.</summary>
internal sealed record RawRow(int Number, IReadOnlyList<Cell> Cells)
{
    public Cell this[int column] => column < Cells.Count ? Cells[column] : Cell.Empty;

    public int NonBlankCount => Cells.Count(c => !c.IsBlank);
}
