using System.Globalization;
using System.Management.Automation.Language;

namespace PSychic;

internal readonly record struct ListingOptions(FileAttributes Required, bool FilesOnly, bool NameOnly,
    uint? Depth, string? Filter);

internal readonly record struct LineWindow(uint Count, bool Tail);

internal sealed record Plan(string Op, string Path, string Argument = "", bool Recurse = false, bool Force = false,
    ListingOptions Listing = default, LineWindow? Lines = null)
{
    internal ReadStep? Read { get; init; }
    internal ReadTable? Snapshot { get; init; }
    internal IReadOnlyList<ReadStep> Stages { get; init; } = [];

    public static Plan? Parse(string input, int cursor)
    {
        // A using directive can trigger module discovery during PowerShell parsing.
        if ((uint)cursor > input.Length || MayContainUsingDirective(input))
            return null;
        var ast = Parser.ParseInput(input, out _, out var errors);
        if (errors.Length != 0 || ast.EndBlock is not { Unnamed: true, Statements: [PipelineAst pipeline] } ||
            ast.DynamicParamBlock != null || ast.CleanBlock != null ||
            ast.BeginBlock != null || ast.ProcessBlock != null || ast.UsingStatements.Count != 0 ||
            ast.ParamBlock != null || ast.EndBlock.Traps?.Count > 0 || pipeline.Background)
            return null;

        var members = new Stack<string>();
        if (pipeline.PipelineElements is [CommandExpressionAst expression])
        {
            if (expression.Redirections.Count != 0) return null;
            var node = expression.Expression;
            if (node is StringConstantExpressionAst quoted)
                return AtCursor(quoted, cursor) ? new("structure", quoted.Value) : null;
            while (node is MemberExpressionAst member && member is not InvokeMemberExpressionAst &&
                   !member.Static && member.Member is StringConstantExpressionAst name && !name.Value.Contains('.'))
            {
                members.Push(name.Value);
                node = member.Expression;
            }
            if (node is not ParenExpressionAst { Pipeline: PipelineAst inner }) return null;
            pipeline = inner;
        }

        bool json = pipeline.PipelineElements is [_, CommandAst convert] &&
            convert.GetCommandName()?.Equals("ConvertFrom-Json", StringComparison.OrdinalIgnoreCase) == true &&
            convert.CommandElements.Count == 1 && convert.Redirections.Count == 0 &&
            convert.InvocationOperator == TokenKind.Unknown;
        if ((!json && members.Count != 0) ||
            pipeline.Background || pipeline.PipelineElements[0] is not CommandAst command ||
            command.Redirections.Count != 0 || command.InvocationOperator != TokenKind.Unknown ||
            command.CommandElements[0] is not StringConstantExpressionAst verb)
            return null;

        var source = Source(command, verb.Value, cursor, json);
        if (source == null || json || pipeline.PipelineElements.Count == 1) return source;
        if (source.Read == null && source.Op is not ("text" or "list")) return null;
        if (source.Op == "text" && command.CommandElements.OfType<CommandParameterAst>()
            .Any(p => CommandSyntax.Parameter("text", p.ParameterName) == "raw")) return null;
        var stages = new List<ReadStep>();
        foreach (var element in pipeline.PipelineElements.Skip(1))
        {
            if (element is not CommandAst stage || ReadSyntax.Parse(stage, stageOnly: true) is not { } step)
                return null;
            stages.Add(step);
        }
        return source with { Stages = stages };

        Plan? Source(CommandAst command, string name, int cursor, bool json)
        {
            if (!json && ReadSyntax.Known(name))
                return ReadSyntax.Parse(command, stageOnly: false) is { } read
                    ? new Plan(read.Op, read.Get("path") ?? read.Get("literalpath") ?? "") { Read = read }
                    : null;
            return FileSource(command, name, cursor, json, members);
        }
    }

    private static Plan? FileSource(CommandAst command, string name, int cursor, bool json, Stack<string> members)
    {
        var op = CommandSyntax.Operation(name);
        if (op == "convert" || json && op != "text") return null;
        if (json) op = "json";
        var args = command.CommandElements.Skip(1).ToArray();
        // Only model the built-in mkdir function's single literal directory form.
        bool mkdir = op == "mkdir";
        if (mkdir)
        {
            if (args is not [StringConstantExpressionAst]) return null;
            op = "new";
        }
        if (op == "structure")
        {
            if (args.Length == 0 && AtCursor(command.CommandElements[0], cursor) && name.IndexOfAny(['.', '\\', '/']) >= 0)
                return new(op, name);
            if (args.Any(a => a is not (StringConstantExpressionAst or CommandParameterAst { Argument: null })))
                return null;
            var current = args.OfType<StringConstantExpressionAst>().FirstOrDefault(a => AtCursor(a, cursor));
            return current == null ? null : new(op, current.Value);
        }

        string? path = null, argument = mkdir ? "Directory" : null, child = null;
        bool recurse = false, force = false, literal = false;
        var seen = new HashSet<string>();
        FileAttributes required = 0;
        bool filesOnly = false, nameOnly = false;
        uint? depth = null;
        string? filter = null;
        LineWindow? lines = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is CommandParameterAst parameter)
            {
                if (parameter.Argument != null) return null;
                var key = CommandSyntax.Parameter(op, parameter.ParameterName);
                if (key == null || !seen.Add(key)) return null;
                switch (key)
                {
                    case "recurse": recurse = true; continue;
                    case "force" when op is "remove" or "list" or "text" or "json": force = true; continue;
                    case "raw": continue;
                    case "file": filesOnly = true; continue;
                    case "directory": required |= FileAttributes.Directory; continue;
                    case "hidden": required |= FileAttributes.Hidden; continue;
                    case "readonly": required |= FileAttributes.ReadOnly; continue;
                    case "system": required |= FileAttributes.System; continue;
                    case "name" when op == "list": nameOnly = true; continue;
                    case "totalcount" or "tail" when op == "text":
                        if (lines != null || ++i >= args.Length || !Number(args[i], out var count) ||
                            key == "tail" && count > int.MaxValue) return null;
                        lines = new(count, key == "tail");
                        continue;
                    case "depth":
                        if (++i >= args.Length || !Number(args[i], out var levels)) return null;
                        depth = levels;
                        recurse = true;
                        continue;
                }
                if (++i >= args.Length || args[i] is not StringConstantExpressionAst value) return null;
                if ((key == "path" || key == "literalpath" && op != "new") && path == null)
                {
                    path = value.Value;
                    literal = key == "literalpath";
                }
                else if (key == "filter" && op == "list" && value.Value.Length > 0 &&
                    value.Value.IndexOfAny(['\\', '/', ':', '<', '>', '"', '\0']) < 0)
                    filter = value.Value;
                else if (key == "name" && op == "new" && value.Value is not ("." or "..") &&
                    !string.IsNullOrWhiteSpace(value.Value) && value.Value.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0)
                    child = value.Value;
                else if (argument == null && (op, key) is ("new", "itemtype") or ("move", "destination") or ("diff", "value"))
                    argument = value.Value;
                else return null;
            }
            else if (args[i] is StringConstantExpressionAst value)
            {
                if (path == null) path = value.Value;
                else if (argument == null && op is "move" or "diff") argument = value.Value;
                else return null;
            }
            else return null;
        }

        if (op == "list") path ??= ".";
        if (child != null)
        {
            if (path != null && string.IsNullOrWhiteSpace(path)) return null;
            path = path == null ? child : System.IO.Path.Join(path, child);
        }
        if (lines != null && seen.Contains("raw") || filesOnly && required.HasFlag(FileAttributes.Directory) ||
            string.IsNullOrWhiteSpace(path) || (op is "move" or "diff" && argument == null) ||
            op == "move" && (string.IsNullOrWhiteSpace(argument) || argument.IndexOfAny(['*', '?', '[', ']']) >= 0) ||
            (op is not ("remove" or "list" or "text") || literal) && path.IndexOfAny(['*', '?']) >= 0 ||
            !literal && path.IndexOfAny(['[', ']']) >= 0 ||
            op == "new" && argument?.ToLowerInvariant() is not (null or "file" or "directory"))
            return null;
        return new(op, path, json ? string.Join('.', members) : argument ?? "", recurse, force,
            new(required, filesOnly, nameOnly, depth, filter), lines);
    }

    private static bool MayContainUsingDirective(ReadOnlySpan<char> input)
    {
        const string keyword = "using";
        int i;
        while ((i = input.IndexOf(keyword, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = i + keyword.Length;
            if ((i == 0 || !char.IsAsciiLetterOrDigit(input[i - 1])) &&
                (end == input.Length || !char.IsAsciiLetterOrDigit(input[end]))) return true;
            input = input[end..];
        }
        return false;
    }

    private static bool Number(CommandElementAst node, out uint number) =>
        uint.TryParse(node is StringConstantExpressionAst value ? value.Value : node.Extent.Text,
            NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static bool AtCursor(Ast node, int cursor) =>
        node.Extent.StartOffset <= cursor && cursor <= node.Extent.EndOffset;
}
