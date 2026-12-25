namespace PSychic;

internal static class CommandSyntax
{
    internal static string Operation(string name) => name.ToLowerInvariant() switch
    {
        "get-content" or "gc" or "cat" or "type" => "text",
        "get-childitem" or "ls" or "gci" or "dir" => "list",
        "import-csv" or "ipcsv" => "csv",
        "remove-item" or "rm" or "ri" or "del" or "erase" or "rd" or "rmdir" => "remove",
        "move-item" or "mv" or "mi" or "move" => "move",
        "set-content" => "diff",
        "new-item" or "ni" => "new",
        "mkdir" or "md" => "mkdir",
        "convertfrom-json" => "convert",
        _ => "structure"
    };

    // Windows pwsh 7.7.1 metadata, not live command discovery. Unsupported parameters
    // still participate in prefix collisions (e.g. Force and FollowSymlink).
    private const string Common = "verbose:vb debug:db erroraction:ea warningaction:wa informationaction:infa " +
        "progressaction:proga errorvariable:ev warningvariable:wv informationvariable:iv outvariable:ov " +
        "outbuffer:ob pipelinevariable:pv ";
    private const string Changes = "whatif:wi confirm:cf ";
    private const string Paths = "path literalpath:pspath:lp ";
    private const string FileSystem = Paths + "filter include exclude force credential ";
    private const string Content = FileSystem + "encoding asbytestream stream ";

    private static readonly Dictionary<string, Dictionary<string, string>> Parameters = new()
    {
        ["text"] = Names(Content + "readcount totalcount:first:head tail:last delimiter wait raw"),
        ["list"] = Names(FileSystem + "recurse:r:s depth name attributes followsymlink " +
            "directory:ad file:af hidden:ah:h readonly:ar system:as"),
        ["csv"] = Names(Paths + "delimiter useculture header encoding"),
        ["remove"] = Names(Changes + FileSystem + "recurse stream"),
        ["move"] = Names(Changes + FileSystem + "destination passthru"),
        ["diff"] = Names(Changes + Content + "value nonewline passthru"),
        ["new"] = Names(Changes + "path name itemtype:type value:target force credential"),
        ["process"] = Names("name:processname id:pid inputobject includeusername module fileversioninfo:fv:fvi"),
        ["service"] = Names("name:servicename dependentservices:ds requiredservices:sdo:servicesdependedon displayname include exclude inputobject"),
        ["drive"] = Names("name literalname scope psprovider"),
        ["computer"] = Names("property"),
        ["uptime"] = Names("since"),
        ["date"] = Names("date:lastwritetime unixtimeseconds:unixtime year month day hour minute second millisecond displayhint uformat format asutc"),
        ["event"] = Names("listlog logname listprovider providername path:pspath maxevents computername:cn credential filterxpath filterxml filterhashtable force oldest"),
        ["cim"] = Names("cimsession classname resourceuri computername:cn:servername keyonly namespace operationtimeoutsec:ot " +
            "inputobject:ciminstance query querydialect shallow filter property:selectproperties"),
        ["item"] = Names(FileSystem + "stream"),
        ["property"] = Names(Paths + "name:psproperty filter include exclude credential force"),
        ["test"] = Names(Paths + "filter include exclude pathtype:type isvalid credential olderthan newerthan"),
        ["resolve"] = Names(Paths + "relative relativebasepath force credential"),
        ["location"] = Names("psprovider psdrive stack stackname"),
        ["hash"] = Names(Paths + "inputstream algorithm"),
        ["acl"] = Names(Paths + "inputobject audit filter include exclude"),
        ["join"] = Names("path:pspath childpath additionalchildpath resolve extension credential"),
        ["split"] = Names(Paths + "qualifier noqualifier parent leaf leafbase extension resolve isabsolute credential"),
        ["search"] = Names(Paths + "culture inputobject pattern raw simplematch casesensitive quiet list noemphasis include exclude notmatch allmatches encoding context"),
        ["command"] = Names("name verb noun module:pssnapin excludemodule fullyqualifiedmodule commandtype:type totalcount syntax " +
            "showcommandinfo argumentlist:args all listimported parametername parametertype usefuzzymatching fuzzyminimumdistance useabbreviationexpansion"),
        ["alias"] = Names("name exclude scope definition"),
        ["help"] = Names("name path category detailed full examples parameter component functionality role online showwindow"),
        ["module"] = Names("name fullyqualifiedname all listavailable psedition skipeditioncheck refresh pssession cimsession cimresourceuri cimnamespace"),
        ["history"] = Names("id count"),
        ["variable"] = Names("name valueonly include exclude scope"),
        ["job"] = Names("includechildjob childjobstate hasmoredata before after newest id name instanceid state command filter"),
        ["policy"] = Names("scope list"),
        ["member"] = Names("inputobject name membertype:type view static force"),
        ["select"] = Names("inputobject property excludeproperty expandproperty unique caseinsensitive last first skip skiplast wait index skipindex"),
        ["sort"] = Names("stable descending unique top bottom inputobject property culture casesensitive"),
        ["where"] = Names("inputobject filterscript property value eq:ieq ceq ne:ine cne gt:igt cgt lt:ilt clt ge:ige cge le:ile cle " +
            "like:ilike clike notlike:inotlike cnotlike match:imatch cmatch notmatch:inotmatch cnotmatch contains:icontains ccontains " +
            "notcontains:inotcontains cnotcontains in:iin cin notin:inotin cnotin is isnot not"),
        ["group"] = Names("noelement ashashtable:aht asstring inputobject property culture casesensitive"),
        ["measure"] = Names("inputobject property standarddeviation sum allstats average maximum minimum line word character ignorewhitespace")
    };

    private static Dictionary<string, string> Names(string metadata)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string group in (Common + metadata).Split(' '))
        {
            var forms = group.Split(':');
            foreach (string form in forms) names.Add(form, forms[0]);
        }
        return names;
    }

    internal static string? Parameter(string op, string name)
    {
        var names = Parameters[op switch { "json" => "text", "propertyvalue" => "property", _ => op }];
        if (names.TryGetValue(name, out var exact)) return exact;
        string? match = null;
        foreach (var (form, canonical) in names)
        {
            if (!form.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null && match != canonical) return null;
            match = canonical;
        }
        return match;
    }
}
