using System.Globalization;
using System.IO.Enumeration;

namespace PSychic;

internal sealed record ReadStep(string Op, Dictionary<string, string[]> Arguments)
{
    public bool Has(string name) => Arguments.ContainsKey(name);
    public string? Get(string name) => Values(name).FirstOrDefault();
    public string[] Values(string name) => Arguments.GetValueOrDefault(name) ?? [];
    public static bool Matches(string value, string? pattern) => pattern == null ||
        (pattern.IndexOfAny(['*', '?']) < 0 ? value.StartsWith(pattern, StringComparison.OrdinalIgnoreCase)
            : FileSystemName.MatchesSimpleExpression(pattern, value));
}

// Only copied scalar fields cross from a provider into the pipeline. Never inspect
// arbitrary PowerShell objects or evaluate getters to implement a projection.
internal sealed class ReadRow : Dictionary<string, object?>
{
    public ReadRow() : base(StringComparer.OrdinalIgnoreCase) { }

    internal string Text(string name) => Convert.ToString(this.GetValueOrDefault(name), CultureInfo.InvariantCulture) ?? "";
}

internal sealed record ReadTable(string[] Columns, IReadOnlyList<ReadRow> Rows, bool Partial = false, string? Hint = null)
{
    internal Type? SourceType { get; init; }
    // 550 processes, 312 services and 179 loaded cmdlets on the target host.
    // Match the local directory budget and reserve one lookahead for (...).
    internal const int Limit = 1024;
    internal static ReadTable From(string[] columns, IEnumerable<ReadRow> source)
    {
        var rows = source.Take(Limit + 1).ToList();
        if (rows.Count <= Limit) return new(columns, rows);
        rows.RemoveAt(Limit);
        return new(columns, rows, true);
    }
    internal static ReadTable Message(string text) => new([], [], Hint: text);
    internal static ReadTable Value(string text) => new(["Value"], [new() { ["Value"] = text }]);
}
