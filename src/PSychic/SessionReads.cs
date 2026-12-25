using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Reflection;
using Microsoft.PowerShell;
using Microsoft.PowerShell.Commands;

namespace PSychic;

internal static class SessionReads
{
    // PowerShell 7.7.1 exposes no public, discovery-free enumeration of loaded
    // commands. Bind only the local engine's fixed tables and fail closed on drift.
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static bool Handles(string op) => op is "command" or "alias" or "help" or "module"
        or "history" or "variable" or "job" or "policy";

    private static object Property(object instance, string name) =>
        instance.GetType().GetProperty(name, Flags)?.GetValue(instance) ?? throw new MissingMemberException(name);

    private static T Table<T>(object state, string method) =>
        state.GetType().GetMethod(method, Flags, Type.EmptyTypes)?.Invoke(state, null) is T table
            ? table : throw new MissingMemberException(method);

    internal static ReadTable? Capture(ReadStep step)
    {
        string? name = step.Get("name");
        if (step.Op == "help" || step.Has("syntax"))
            return ReadTable.From(step.Has("syntax") ? ["Name", "Syntax", "Aliases"] : ["Name", "Synopsis", "Syntax", "Aliases"],
                ReadSyntax.Usage(name));
        var runspace = Runspace.DefaultRunspace;
        if (runspace?.GetType().FullName != "System.Management.Automation.Runspaces.LocalRunspace" ||
            runspace.GetType().Assembly != typeof(Runspace).Assembly) return null;
        try
        {
            var state = Property(Property(runspace, "ExecutionContext"), "TopLevelSessionState");
            return step.Op switch
            {
                "command" => LoadedCommands(state, name),
                "alias" => ReadTable.From(["Name", "Definition"], Aliases(state)
                    .Where(p => ReadStep.Matches(p.Key, name) && p.Value.GetType() == typeof(AliasInfo) &&
                        ReadStep.Matches(p.Value.Definition, step.Get("definition")))
                    .Select(p => new ReadRow { ["Name"] = p.Key, ["Definition"] = p.Value.Definition })),
                "variable" => Variables(state, name),
                "module" => ReadTable.From(["Name", "Version"],
                    ((IDictionary<string, PSModuleInfo>)Property(state, "ModuleTable")).Values
                    .Where(m => ReadStep.Matches(m.Name, name))
                    .Select(m => new ReadRow { ["Name"] = m.Name, ["Version"] = m.Version.ToString() })),
                "history" => History(Property(runspace, "History"), step),
                "job" => ReadTable.From(["Id", "Name", "State"],
                    ((JobRepository)Property(runspace, "JobRepository")).Jobs
                    .Where(j => ReadStep.Matches(j.Name, name) && (!step.Has("id") || j.Id.ToString() == step.Get("id")) &&
                        ReadStep.Matches(j.JobStateInfo.State.ToString(), step.Get("state")))
                    .Select(j => new ReadRow { ["Id"] = j.Id, ["Name"] = j.Name, ["State"] = j.JobStateInfo.State.ToString() })),
                "policy" => Policy(step.Has("list")),
                _ => null
            };
        }
        catch (Exception ex) when (ex is MissingMemberException or TargetInvocationException or InvalidCastException
            or InvalidOperationException or AmbiguousMatchException or MemberAccessException or TypeLoadException)
        {
            return ReadTable.Message("Session metadata unavailable");
        }
    }

    private static IDictionary<string, AliasInfo> Aliases(object state) =>
        Table<IDictionary<string, AliasInfo>>(state, "GetAliasTable");

    private static ReadTable LoadedCommands(object state, string? name)
    {
        var table = ReadTable.From(["Name", "CommandType", "Source"], Commands(state, name));
        if (table.Rows.Count != 0) return table;
        return name != null && ReadSyntax.Known(name)
            ? ReadTable.Message("Command not loaded. Use help for preview syntax.")
            : ReadTable.Message("No matching loaded commands");
    }

    private static IEnumerable<ReadRow> Commands(object state, string? name)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<(string Name, string Kind, CommandInfo Command)> Loaded()
        {
            foreach (var (key, alias) in Aliases(state)) yield return (key, "Alias", alias);
            foreach (var (key, function) in Table<IDictionary<string, FunctionInfo>>(state, "GetFunctionTable"))
                yield return (key, "Function", function);
            foreach (var (key, cmdlets) in Table<IDictionary<string, List<CmdletInfo>>>(state, "GetCmdletTable"))
                if (cmdlets.Count > 0) yield return (key, "Cmdlet", cmdlets[0]);
        }
        foreach (var (key, kind, command) in Loaded())
            if (ReadStep.Matches(key, name) && names.Add(key))
                yield return new() { ["Name"] = key, ["CommandType"] = kind, ["Source"] = command.ModuleName };
    }

    private static ReadTable Variables(object state, string? name)
    {
        if (state.GetType().GetMethod("GetVariableTableAtScope", Flags, [typeof(string)])?.Invoke(state, ["global"])
            is not IDictionary<string, PSVariable> variables) throw new MissingMemberException();
        // Both Value and GetValueRaw are virtual. For plain variables inspect only
        // the storage type; never invoke a custom variable or stringify its value.
        var storage = typeof(PSVariable).GetField("_value", Flags) ?? throw new MissingFieldException();
        return ReadTable.From(["Name", "Type"], variables.Where(p => ReadStep.Matches(p.Key, name))
            .Select(p => new ReadRow
            {
                ["Name"] = p.Key,
                ["Type"] = p.Value.GetType() == typeof(PSVariable)
                    ? storage.GetValue(p.Value)?.GetType().Name ?? "null" : p.Value.GetType().Name
            }));
    }

    private static ReadTable History(object history, ReadStep step)
    {
        long id = step.Get("id") is { } key ? long.Parse(key) : 0;
        long count = step.Get("count") is { } n ? long.Parse(n) : id == 0 ? ReadTable.Limit + 1 : 1;
        var entries = history.GetType().GetMethod("GetEntries", Flags, [typeof(long), typeof(long), typeof(SwitchParameter)]);
        if (entries?.Invoke(history, [id, Math.Min(count, ReadTable.Limit + 1L), new SwitchParameter(id == 0)])
            is not HistoryInfo[] items) throw new MissingMemberException();
        var recent = id == 0 ? items.Reverse() : items;
        return ReadTable.From(["Id", "CommandLine"], recent.Select(h => new ReadRow
            { ["Id"] = h.Id, ["CommandLine"] = h.CommandLine, ["ExecutionStatus"] = h.ExecutionStatus.ToString() }));
    }

    private static ReadTable Policy(bool list)
    {
        var support = typeof(Runspace).Assembly.GetType("System.Management.Automation.Internal.SecuritySupport", true)!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        const string shell = "Microsoft.PowerShell";
        var method = support.GetMethod("GetExecutionPolicy", flags,
            list ? [typeof(string), typeof(ExecutionPolicyScope)] : [typeof(string)]) ?? throw new MissingMethodException();
        if (!list) return ReadTable.Value(((ExecutionPolicy)method.Invoke(null, [shell])!).ToString());
        ExecutionPolicyScope[] scopes = [ExecutionPolicyScope.MachinePolicy, ExecutionPolicyScope.UserPolicy,
            ExecutionPolicyScope.Process, ExecutionPolicyScope.CurrentUser, ExecutionPolicyScope.LocalMachine];
        return ReadTable.From(["Scope", "ExecutionPolicy"], scopes.Select(s => new ReadRow
            { ["Scope"] = s.ToString(), ["ExecutionPolicy"] = ((ExecutionPolicy)method.Invoke(null, [shell, s])!).ToString() }));
    }
}
