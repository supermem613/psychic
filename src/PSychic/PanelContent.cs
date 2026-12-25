using System.Management.Automation.Host;
using System.Text.Json;

namespace PSychic;

internal enum RowKind { Content, Listing, Completion, Error, Table }

public sealed class PanelContent
{
    internal const string Incomplete = "(...)";
    private readonly string[] lines;
    private readonly int total;
    private readonly bool partial;
    private readonly RowKind kind;
    private readonly int valueStart;
    public string Summary { get; }
    public int Height => Math.Max(1, lines.Length);

    internal PanelContent(string summary) : this(summary, summary.Length) { }

    private PanelContent(string summary, int valueStart)
    {
        Summary = summary;
        this.valueStart = valueStart;
        lines = [];
    }

    private PanelContent(string[] rows, int count, bool partial, RowKind kind)
        : this(partial ? $"{rows[0]}  {Incomplete}" : rows[0], 0)
    {
        lines = rows;
        total = count;
        this.partial = partial;
        this.kind = kind;
    }

    private PanelContent(string error, RowKind kind) : this(error) => this.kind = kind;

    internal static PanelContent Error(string text) => new(text, RowKind.Error);

    internal static PanelContent? DecodeRead(string wire, bool partial)
    {
        if (wire == "data:" && partial) return new(Incomplete);
        if (wire.Length <= 5) return null;
        string prefix = partial ? Incomplete + " " : "";
        return wire[..5] switch
        {
            "hint:" => new(wire[5..]),
            "data:" => new(prefix + wire[5..], prefix.Length),
            _ => null
        };
    }

    internal static PanelContent? Decode(string wire, int available, bool partial, RowKind kind = RowKind.Content)
    {
        try
        {
            using var json = JsonDocument.Parse(wire);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 2 ||
                root[0].ValueKind != JsonValueKind.Number || !root[0].TryGetInt32(out int count) || count < 0 ||
                root[1].ValueKind != JsonValueKind.Array || root[1].GetArrayLength() != Math.Min(available, count))
                return null;
            var rows = new string[root[1].GetArrayLength()];
            int i = 0;
            foreach (var element in root[1].EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } text ||
                    !PreviewEngine.DisplaySafe(text)) return null;
                rows[i++] = text;
            }
            if (rows.Length == 0) return new(partial ? Incomplete : "Empty file");
            return new(rows, count, partial, kind);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    public BufferCell[,]? Paint(BufferCell[,] original) => Paint(original, false);

    public BufferCell[,]? Paint(BufferCell[,] original, bool overlay)
    {
        int width = original.GetLength(1);
        int height = overlay ? Math.Min(Height, original.GetLength(0)) : 0;
        while (height < Math.Min(Height, original.GetLength(0)))
        {
            int x = 0;
            while (x < width && original[height, x].Character == ' ') x++;
            if (x != width) break;
            height++;
        }
        int gutter = Math.Max(3, height.ToString().Length + 1);
        if (height == 0 || width <= gutter + 2 + 3) return null;
        bool clipped = partial || total > height;
        bool listing = kind is RowKind.Listing or RowKind.Completion or RowKind.Table;
        bool numbered = lines.Length > 0 && !listing;
        var painted = new BufferCell[height, width];
        for (int y = 0; y < height; y++)
        {
            bool footer = clipped && height > 1 && y == height - 1;
            string line = kind == RowKind.Error ? "! " + Summary : Summary;
            int hintStart = width;
            if (footer)
            {
                line = (listing ? "" : new string(' ', gutter + 2)) +
                    (partial ? Incomplete : $"+{total - y} more {(listing ? "entries" : "lines")}");
            }
            else if (lines.Length > 0)
            {
                line = kind switch
                {
                    RowKind.Completion => "\u203a " + lines[y],
                    RowKind.Listing or RowKind.Table => lines[y],
                    _ => (y + 1).ToString().PadLeft(gutter - 1) + " \u2502 " + lines[y]
                };
                if (height == 1 && clipped)
                {
                    var suffix = partial ? "  " + Incomplete : $"  (+{total - 1} more)";
                    int available = width - suffix.Length;
                    int prefix = numbered ? gutter + 2 : kind == RowKind.Completion ? 2 : 0;
                    if (line.Length <= available || available > prefix + 3)
                    {
                        hintStart = line.Length <= available ? line.Length : available - 3;
                        line = Clip(line, available) + suffix;
                    }
                    else
                    {
                        hintStart = partial ? 0 : Math.Min(line.Length, width - 3);
                        line = partial ? Incomplete : line[..hintStart] + "...";
                    }
                }
            }
            if (line.Length > width) hintStart = width - 3;
            line = Clip(line, width);
            var ink = footer || kind is RowKind.Completion or RowKind.Error ? ConsoleColor.Yellow
                : kind == RowKind.Listing && lines[y].EndsWith('\\') ? ConsoleColor.Cyan : ConsoleColor.Gray;
            for (int x = 0; x < width; x++)
            {
                var cell = original[y, x];
                if (x < line.Length || overlay)
                {
                    // Only the panel's own single-cell glyphs may bypass the ASCII width guard.
                    char c = x >= line.Length ? ' ' : line[x];
                    if (c is < ' ' or > '~' && !(numbered && x == gutter && c == '\u2502') &&
                        !(kind == RowKind.Completion && x == 0 && c == '\u203a')) c = '?';
                    var foreground = x >= hintStart || x < valueStart ? ConsoleColor.Yellow
                        : numbered && !footer && x <= gutter ? ConsoleColor.DarkCyan : ink;
                    cell = new(c, foreground, cell.BackgroundColor, BufferCellType.Complete);
                }
                painted[y, x] = cell;
            }
        }
        return painted;
    }

    private static string Clip(string text, int width) =>
        text.Length <= width ? text : text[..(width - 3)] + "...";

    public static bool PromptMovedUp(BufferCell[,] current, BufferCell[,] prompt, int width)
    {
        if (current.GetLength(0) != 2 || prompt.GetLength(0) != 1 ||
            current.GetLength(1) != prompt.GetLength(1) || width > current.GetLength(1)) return false;
        if (width <= 0) width = prompt.GetLength(1);
        bool moved = false;
        for (int x = 0; x < width; x++)
        {
            if (!current[0, x].Equals(prompt[0, x])) return false;
            if (!current[1, x].Equals(prompt[0, x])) moved = true;
        }
        return moved;
    }

    public static bool Restore(BufferCell[,] current, BufferCell[,] painted, BufferCell[,] original)
    {
        if (current.GetLength(0) != painted.GetLength(0) || current.GetLength(1) != painted.GetLength(1))
            return false;
        bool changed = false;
        for (int y = 0; y < current.GetLength(0); y++)
            for (int x = 0; x < current.GetLength(1); x++)
            {
                if (!current[y, x].Equals(painted[y, x]) || painted[y, x].Equals(original[y, x])) continue;
                current[y, x] = original[y, x];
                changed = true;
            }
        return changed;
    }
}
