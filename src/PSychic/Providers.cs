using System.Text.Json;

namespace PSychic;

internal static class Providers
{
    internal static PanelContent? Preview(Lazy<PreviewEngine> engine, Plan plan, string directory, int rows, CancellationToken token)
    {
        var files = new LocalFiles(directory);
        if (plan.Read != null || plan.Stages.Count != 0)
        {
            var table = plan.Read switch
            {
                { } step when SessionReads.Handles(step.Op) => plan.Snapshot,
                { Op: "process" or "service" or "drive" or "computer" or "uptime" or "date" or "event" or "cim" } step =>
                    SystemReads.Read(step, token),
                _ => FileReads.Read(plan, directory, token)
            };
            return RenderTable(table);
        }
        if (plan.Op is "remove" or "list")
        {
            var match = files.Matches(plan, token);
            if (match == null) return null;
            if (plan.Op == "list")
            {
                if (match.Names.Count == 0) return new(match.Partial ? PanelContent.Incomplete : "No matches");
                return RenderNames(match.Names, match.Partial, RowKind.Listing);
            }
            string estimate = $"Remove estimate: {Counts(match)}, {match.Bytes} logical {(match.Bytes == 1 ? "byte" : "bytes")}";
            return Render("literal", estimate, match.Partial || !plan.Recurse && match.Directories > 0);
        }
        if (plan.Op == "text" && plan.Path.IndexOfAny(['*', '?']) >= 0)
        {
            var matches = files.ReadMatches(plan, out bool matched, token);
            if (matches == null) return null;
            if (!matched) return new(matches.Partial ? PanelContent.Incomplete : "No matches");
            if (plan.Lines is { Count: 0 }) return new("No lines");
            return Render("text", matches.Text, matches.Partial, matches.Bytes);
        }
        var path = files.Resolve(plan.Path, out bool missingParent);
        if (plan.Op is "text" or "json")
        {
            if (missingParent) return PanelContent.Error("Path not found");
            if (path is { Exists: false })
            {
                return files.Completions(path, plan.Force, token) is { Names.Count: > 0 } matches
                    ? RenderNames(matches.Names, matches.Partial, RowKind.Completion)
                    : PanelContent.Error("File not found");
            }
            if (path is { IsDirectory: true }) return PanelContent.Error("Expected a file, found a directory");
        }
        if (path == null) return null;
        if (plan.Op == "new")
        {
            string type = plan.Argument.Equals("directory", StringComparison.OrdinalIgnoreCase) ? "directory" : "file";
            return Render("literal", $"New {type}: {(path.Exists ? "conflict" : "available")}", false);
        }
        if (plan.Op == "diff" && !path.Exists) return Render("diff", "", false);
        if (!path.Exists) return null;
        if (plan.Op == "move")
        {
            if (path.IsJunction || Path.GetDirectoryName(path.FullName) == null) return null;
            var target = files.Resolve(plan.Argument);
            if (target?.IsDirectory == true)
                target = files.Resolve(Path.Join(target.FullName, Path.GetFileName(path.FullName)));
            if (target == null) return null;
            bool conflict = target.Exists || path.IsDirectory &&
                target.DeviceName.StartsWith(path.DeviceName + "\\", StringComparison.OrdinalIgnoreCase);
            string display = Path.IsPathFullyQualified(plan.Argument)
                ? target.FullName : Path.GetRelativePath(directory, target.FullName);
            return Render("literal", $"Move {(conflict ? "conflict" : "estimate")}: {display}", false);
        }
        if (plan.Op == "structure" && path.IsDirectory)
        {
            var items = files.List(plan.Path, "*", false, false, token);
            return items == null ? null : Render("literal", Counts(items), items.Partial);
        }
        if (plan.Op is not ("structure" or "text" or "json" or "csv" or "diff")) return null;
        if (plan.Lines is { Count: 0 }) return new("No lines");
        var file = LocalFiles.Read(path, token, plan.Lines);
        return file == null ? null : Render(plan.Op, file.Text, file.Partial, file.Bytes);

        PanelContent? RenderTable(ReadTable? table)
        {
            if (table == null) return null;
            if (table.Hint != null) return new(table.Hint);
            foreach (var stage in plan.Stages)
            {
                token.ThrowIfCancellationRequested();
                table = ReadStages.Apply(table, stage, token);
                if (table == null) return null;
            }
            if (table.Rows.Count == 0) return new(table.Partial ? PanelContent.Incomplete : "No matches");
            if (table.Columns.Length == 0) return null;
            string Line(ReadRow row)
            {
                token.ThrowIfCancellationRequested();
                string Field(string name)
                {
                    string text = row.Text(name).Replace('\r', ' ').Replace('\n', ' ');
                    return table.Columns.Length == 1 ? text : $"{name}: {text}";
                }
                return string.Join("  ", table.Columns.Select(Field));
            }
            return Render("rows", string.Join('\n', table.Rows.Select(Line)) + "\n", table.Partial, kind: RowKind.Table);
        }

        PanelContent? RenderNames(IEnumerable<string> names, bool partial, RowKind kind)
        {
            var ordered = names.OrderByDescending(name => name.EndsWith('\\'))
                .ThenBy(name => name, StringComparer.OrdinalIgnoreCase);
            return Render("rows", string.Join('\n', ordered), partial, kind: kind);
        }

        PanelContent? Render(string op, string text, bool partial, long bytes = 0, RowKind kind = RowKind.Content)
        {
            token.ThrowIfCancellationRequested();
            if (op == "text") op = "rows";
            var input = JsonSerializer.SerializeToUtf8Bytes(new
            {
                op, text, partial, bytes, rows, ext = Path.GetExtension(plan.Path),
                member = op == "json" ? plan.Argument : "",
                value = op == "diff" ? plan.Argument + Environment.NewLine : ""
            });
            // The exchange region is 4 MiB. 512 KiB of control bytes expands sixfold in JSON.
            if (input.Length > PreviewEngine.ExchangeBytes) return null;
            token.ThrowIfCancellationRequested();
            var response = engine.Value.Preview(input);
            if (response is not { Kind: PreviewKind.Success, Text.Length: > 0 }) return null;
            return op switch
            {
                "rows" => PanelContent.Decode(response.Text, rows, partial, kind),
                "json" or "csv" => PanelContent.DecodeRead(response.Text, partial),
                _ => new(response.Text)
            };
        }

        static string Counts(DirectorySnapshot items) =>
            $"{items.Files} {(items.Files == 1 ? "file" : "files")}, {items.Directories} {(items.Directories == 1 ? "directory" : "directories")}";
    }
}
