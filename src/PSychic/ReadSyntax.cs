using System.Globalization;
using System.Management.Automation.Language;

namespace PSychic;

internal static class ReadSyntax
{
    private sealed record Form(string Op, string Names, string Synopsis, string Positionals = "", string Named = "",
        string Switches = "", bool Stage = false);

    private static readonly Form[] Forms =
    [
        new("process", "Get-Process gps ps", "Local processes, CPU seconds and memory in bytes", "name", "id"),
        new("service", "Get-Service gsv", "Local service status", "name", "displayname"),
        new("drive", "Get-PSDrive gdr", "Local disk space in bytes", "name", "psprovider"),
        new("computer", "Get-ComputerInfo gin", "Operating system and hardware", "property"),
        new("uptime", "Get-Uptime", "Elapsed time since boot", Switches: "since"),
        new("date", "Get-Date", "Local date and time", Named: "format"),
        new("event", "Get-WinEvent", "Local event headers", "logname", "maxevents", "oldest"),
        new("cim", "Get-CimInstance gcim", "Selected local CIM classes", "classname", "property"),
        new("item", "Get-Item gi", "File or directory metadata", "path", "literalpath"),
        new("property", "Get-ItemProperty gp", "File properties", "path name", "literalpath"),
        new("propertyvalue", "Get-ItemPropertyValue gpv", "A file property value", "path name", "literalpath"),
        new("test", "Test-Path", "Check a local path", "path", "literalpath pathtype"),
        new("resolve", "Resolve-Path rvpa", "Resolve an existing path", "path", "literalpath", "relative"),
        new("location", "Get-Location gl pwd", "Current directory"),
        new("hash", "Get-FileHash", "Digest of a local file", "path", "literalpath algorithm"),
        new("acl", "Get-Acl", "Local owner and access rules", "path", "literalpath"),
        new("join", "Join-Path", "Combine path components", "path childpath"),
        new("split", "Split-Path", "Extract a path component", "path", "literalpath", "parent leaf leafbase extension qualifier noqualifier"),
        new("search", "Select-String sls", "Find matching lines", "pattern path", "literalpath", "simplematch casesensitive"),
        new("command", "Get-Command gcm", "Loaded commands only", "name", Switches: "syntax"),
        new("alias", "Get-Alias gal", "Alias definitions", "name", "definition"),
        new("help", "Get-Help help", "Supported preview syntax", "name"),
        new("module", "Get-Module gmo", "Loaded modules", "name"),
        new("history", "Get-History h ghy history", "Recent commands in this tab", "id count"),
        new("variable", "Get-Variable gv", "Global variable names and types only", "name"),
        new("job", "Get-Job gjb", "Local job status", "name", "id state"),
        new("policy", "Get-ExecutionPolicy", "Execution policy", Switches: "list"),
        new("member", "Get-Member gm", "Snapshot fields and known methods", "name", Stage: true),
        new("select", "Select-Object select", "Select columns and rows", "property", "first last skip", "unique", true),
        new("sort", "Sort-Object sort", "Order rows by property", "property", Switches: "descending unique", Stage: true),
        new("where", "Where-Object where ?", "Filter by a literal comparison", "property", "eq ne gt ge lt le like notlike", Stage: true),
        new("group", "Group-Object group", "Count rows by property", "property", Switches: "noelement", Stage: true),
        new("measure", "Measure-Object measure", "Count rows or aggregate values", "property", Switches: "sum average minimum maximum", Stage: true)
    ];

    private static readonly Dictionary<string, Form> Commands = Forms
        .SelectMany(f => f.Names.Split(' ').Select(name => (name, f)))
        .ToDictionary(pair => pair.name, pair => pair.f, StringComparer.OrdinalIgnoreCase);

    internal static bool Known(string name) => Commands.ContainsKey(name);

    internal static IEnumerable<ReadRow> Usage(string? name)
    {
        Form[] legacy =
        [
            new("text", "Get-Content gc cat type", "Read local text", "path", "literalpath totalcount tail", "force raw"),
            new("list", "Get-ChildItem gci ls dir", "List local files", "path", "literalpath filter depth", "recurse file directory force name"),
            new("csv", "Import-Csv ipcsv", "First record and fields", "path", "literalpath"),
            new("json", "ConvertFrom-Json", "Inspect JSON keys after Get-Content")
        ];
        var forms = Forms.Concat(legacy);
        var exact = forms.FirstOrDefault(f => f.Names.Split(' ').Contains(name, StringComparer.OrdinalIgnoreCase));
        foreach (var form in exact == null ? forms : [exact])
        {
            var names = form.Names.Split(' ');
            if (!names.Any(n => ReadStep.Matches(n, name))) continue;
            var options = (form.Positionals + " " + form.Named).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => $"[-{p} <value>]")
                .Concat(form.Switches.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => $"[-{p}]"));
            yield return new() { ["Name"] = names[0], ["Synopsis"] = form.Synopsis, ["Syntax"] = string.Join(' ', options),
                ["Aliases"] = string.Join(", ", names.Skip(1)) };
        }
    }

    internal static ReadStep? Parse(CommandAst command, bool stageOnly)
    {
        if (command.InvocationOperator != TokenKind.Unknown || command.Redirections.Count != 0 ||
            command.CommandElements[0] is not StringConstantExpressionAst verb ||
            !Commands.TryGetValue(verb.Value, out var form) || form.Stage != stageOnly && form.Op != "search")
            return null;

        var args = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var slots = form.Positionals.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var switches = form.Switches.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var named = form.Named.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var elements = command.CommandElements;
        for (int i = 1; i < elements.Count; i++)
        {
            string key;
            if (elements[i] is CommandParameterAst parameter)
            {
                if (parameter.Argument != null) return null;
                if (CommandSyntax.Parameter(form.Op, parameter.ParameterName) is not { } canonical) return null;
                key = canonical;
                if (switches.Contains(key))
                {
                    if (!args.TryAdd(key, [])) return null;
                    continue;
                }
                if (!slots.Contains(key) && !named.Contains(key) || ++i >= elements.Count) return null;
            }
            else
            {
                if (slots.FirstOrDefault(s => !args.ContainsKey(s) && !(s == "path" && args.ContainsKey("literalpath")))
                    is not { } slot) return null;
                key = slot;
            }
            var values = Literals(elements[i]);
            if (values == null || values.Length > 1 && !(key == "property" && form.Op is "sort" or "select" or "computer" or "cim"
                || key == "name" && form.Op == "property")) return null;
            if (key is "id" or "count" or "maxevents" or "first" or "last" or "skip" &&
                (!int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                 number == 0 && (key is "count" or "maxevents" || form.Op == "history"))) return null;
            if (!args.TryAdd(key, values)) return null;
        }
        var step = new ReadStep(form.Op, args);
        bool path = step.Has("path") || step.Has("literalpath");
        if (step.Has("path") && step.Has("literalpath") ||
            step.Get("literalpath")?.IndexOfAny(['*', '?']) >= 0 ||
            step.Get("path")?.IndexOfAny(['[', ']']) >= 0 ||
            (step.Get("like") ?? step.Get("notlike"))?.IndexOfAny(['[', ']']) >= 0 ||
            step.Get("name")?.IndexOfAny(['[', ']']) >= 0 ||
            step.Has("name") && (step.Has("id") || step.Has("displayname") || step.Has("definition")) ||
            form.Op == "job" && step.Has("state") && (step.Has("name") || step.Has("id"))) return null;
        return form.Op switch
        {
            "item" or "property" or "test" or "resolve" or "hash" when !path => null,
            "propertyvalue" when !path || !step.Has("name") => null,
            "split" when !path || switches.Count(step.Has) > 1 => null,
            "join" when !path || !step.Has("childpath") => null,
            "search" when !step.Has("pattern") || stageOnly == path => null,
            "cim" when !SystemReads.KnownClass(step.Get("classname")) => null,
            "event" when !SystemReads.LocalLog(step.Get("logname")) => null,
            "select" when step.Has("first") && step.Has("last") => null,
            "where" when !step.Has("property") || named.Count(step.Has) != 1 => null,
            "sort" or "group" when !step.Has("property") => null,
            _ => step
        };
    }

    private static string[]? Literals(CommandElementAst element)
    {
        static string? Scalar(ExpressionAst expression) => expression switch
        {
            StringConstantExpressionAst text when !string.IsNullOrWhiteSpace(text.Value) => text.Value,
            ConstantExpressionAst { Value: int or long or double or decimal } number =>
                Convert.ToString(number.Value, CultureInfo.InvariantCulture),
            _ => null
        };
        if (element is ArrayLiteralAst array)
        {
            var result = new List<string>();
            foreach (var item in array.Elements)
                if (Scalar(item) is { } value) result.Add(value);
                else return null;
            return result.Count == 0 ? null : result.ToArray();
        }
        return element is ExpressionAst scalar && Scalar(scalar) is { } single ? [single] : null;
    }
}
