using System.Security.Cryptography;

namespace PSychic;

internal static class FileReads
{
    private static readonly string[] ItemColumns = ["Name", "Length", "LastWriteTime", "Attributes", "FullName"];

    internal static ReadTable? Read(Plan plan, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var files = new LocalFiles(directory);
        var step = plan.Read;
        if (step == null)
            return plan.Op switch
            {
                "list" => List(files, plan, token),
                "text" => Text(files, plan, token),
                _ => null
            };

        string? path = step.Get("path") ?? step.Get("literalpath");
        if (step.Op == "location") return PathValue(directory);
        if (step.Op == "acl") path ??= ".";
        if (path == null || path.StartsWith('\\') || path.StartsWith('/') || path.StartsWith('~') ||
            path.Contains(':') && (!Path.IsPathFullyQualified(path) || path.AsSpan(2).Contains(':'))) return null;
        if (step.Op == "join" && step.Get("childpath") is { } child)
            return child.Contains(':') || child.StartsWith(@"\\") ? null : PathValue(Path.Join(path, child));
        if (step.Op == "split") return Split(step, path);
        if (step.Op == "search")
        {
            var text = Text(files, new("text", path), token);
            if (text == null || text.Hint != null) return text;
            var options = new Dictionary<string, string[]>(step.Arguments, StringComparer.OrdinalIgnoreCase);
            options.Remove("path");
            options.Remove("literalpath");
            return ReadStages.Apply(text, new("search", options), token);
        }

        if (step.Has("path") && path.IndexOfAny(['*', '?']) >= 0)
        {
            if (step.Op is not ("item" or "property" or "propertyvalue" or "resolve" or "test")) return null;
            if (List(files, new("list", path), token) is not { } matches) return null;
            if (step.Op == "test") return Test(step, matches);
            if (step.Op == "resolve")
                return new(["Path"], matches.Rows.Select(row => new ReadRow
                    { ["Path"] = Resolve(row.Text("FullName"), directory, step.Has("relative")) }).ToList(), matches.Partial);
            return Properties(step, matches);
        }
        var item = files.Resolve(path, out bool missingParent);
        if (step.Op == "test")
        {
            if (item == null && !missingParent) return null;
            return Test(step, new([], item is { Exists: true } ? [new() { ["PSIsContainer"] = item.IsDirectory }] : []));
        }
        if (item is not { Exists: true }) return null;
        switch (step.Op)
        {
            case "resolve":
                return PathValue(Resolve(item.FullName, directory, step.Has("relative")));
            case "item" or "property" or "propertyvalue":
                if (ItemRow(item, token) is not { } metadata) return null;
                return Properties(step, new(ItemColumns, [metadata])
                    { SourceType = item.IsDirectory ? typeof(DirectoryInfo) : typeof(FileInfo) });
            case "hash" when !item.IsDirectory:
                return Hash(item, step.Get("algorithm") ?? "SHA256", token);
            case "acl":
                return Acl(item);
            default:
                return null;
        }
    }

    private static ReadTable PathValue(string path) => new(["Path"], [new() { ["Path"] = path }]);

    private static ReadTable? Properties(ReadStep step, ReadTable items)
    {
        var names = step.Values("name").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0) return items;
        var rows = new List<ReadRow>();
        foreach (var item in items.Rows)
        {
            var projected = new ReadRow();
            foreach (string name in names)
            {
                if (!item.TryGetValue(name, out var value)) return null;
                projected[name] = value;
            }
            rows.Add(projected);
        }
        return new(names, rows, items.Partial);
    }

    private static string Resolve(string path, string directory, bool relative)
    {
        if (!relative) return path;
        var result = Path.GetRelativePath(directory, path);
        return result is "." or ".." || result.StartsWith(@"..\") || Path.IsPathRooted(result) ? result : @".\" + result;
    }

    private static ReadTable? Test(ReadStep step, ReadTable matches)
    {
        bool? exists = step.Get("pathtype")?.ToLowerInvariant() switch
        {
            "leaf" => matches.Rows.Any(row => row["PSIsContainer"] is false),
            "container" => matches.Rows.Any(row => row["PSIsContainer"] is true),
            null or "any" => matches.Rows.Count > 0,
            _ => null
        };
        if (exists == false && matches.Partial) return ReadTable.Message(PanelContent.Incomplete);
        return exists == null ? null : new(["Exists"], [new() { ["Exists"] = exists }]);
    }

    private static ReadTable? Split(ReadStep step, string path)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        if (step.Has("leaf")) return ReadTable.Value(Path.GetFileName(trimmed));
        if (step.Has("leafbase")) return ReadTable.Value(Path.GetFileNameWithoutExtension(trimmed));
        if (step.Has("extension")) return ReadTable.Value(Path.GetExtension(trimmed));
        if (step.Has("qualifier")) return path.Length >= 2 && path[1] == ':' ? ReadTable.Value(path[..2]) : null;
        if (step.Has("noqualifier")) return ReadTable.Value(path.Length >= 2 && path[1] == ':' ? path[2..] : path);
        return ReadTable.Value(Path.GetDirectoryName(trimmed) ?? "");
    }

    private static ReadTable? Hash(LocalPath item, string requested, CancellationToken token)
    {
        var name = requested.ToUpperInvariant();
        if (name is not ("SHA256" or "SHA384" or "SHA512" or "SHA1" or "MD5")) return null;
        try
        {
            using var handle = LocalVolume.Open(item.DeviceName, true, out _);
            if (handle == null || (File.GetAttributes(handle) & (LocalFiles.Excluded | FileAttributes.Directory)) != 0)
                return null;
            long size = RandomAccess.GetLength(handle);
            if (size > LocalFiles.ReadLimit) return ReadTable.Message("File exceeds the preview read limit");
            using var hash = IncrementalHash.CreateHash(new HashAlgorithmName(name));
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1);
            var data = new byte[size];
            stream.ReadExactly(data);
            token.ThrowIfCancellationRequested();
            if (stream.Length != size) return null;
            hash.AppendData(data);
            return new(["Hash", "Algorithm", "Path"], [new()
            {
                ["Hash"] = Convert.ToHexString(hash.GetHashAndReset()), ["Algorithm"] = name, ["Path"] = item.FullName
            }]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or CryptographicException) { return null; }
    }

    private static ReadTable? Acl(LocalPath item)
    {
        try
        {
            using var handle = LocalVolume.Open(item.DeviceName, false, out _, control: true);
            if (handle == null || (File.GetAttributes(handle) & LocalFiles.Excluded) != 0 ||
                LocalVolume.Acl(handle) is not { } acl) return null;
            return new(["Owner", "Permissions"], [new() { ["Owner"] = acl.Owner, ["Permissions"] = acl.Permissions }]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static ReadTable? List(LocalFiles files, Plan plan, CancellationToken token)
    {
        var rows = new List<ReadRow>();
        if (files.Matches(plan, token, plan.Listing.NameOnly ? null : rows) is not { } match) return null;
        if (!plan.Listing.NameOnly) return new(ItemColumns, rows, match.Partial);
        return new(["Name"], match.Names.Select(name => new ReadRow { ["Name"] = name }).ToList(), match.Partial);
    }

    private static ReadTable? Text(LocalFiles files, Plan plan, CancellationToken token)
    {
        FileSnapshot? file;
        if (plan.Path.IndexOfAny(['*', '?']) >= 0)
            file = files.ReadMatches(plan, out _, token);
        else
        {
            if (files.Resolve(plan.Path) is not { Exists: true, IsDirectory: false } item) return null;
            file = LocalFiles.Read(item, token, plan.Lines);
        }
        if (file == null) return null;

        IEnumerable<ReadRow> Lines()
        {
            using var reader = new StringReader(file.Text);
            int number = 0;
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                yield return new() { ["LineNumber"] = ++number, ["Line"] = line, ["Length"] = line.Length };
            }
        }
        var table = ReadTable.From(["Line"], Lines());
        return table with { Partial = table.Partial || file.Partial, SourceType = typeof(string) };
    }

    internal static ReadRow? ItemRow(LocalPath item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var handle = LocalVolume.Open(item.DeviceName, false, out _);
            if (handle == null) return null;
            var attributes = File.GetAttributes(handle);
            if ((attributes & LocalFiles.Excluded) != 0) return null;
            return Metadata(item.FullName, attributes, attributes.HasFlag(FileAttributes.Directory) ? 0 :
                RandomAccess.GetLength(handle), File.GetLastWriteTime(handle));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException) { return null; }
    }

    internal static ReadRow Metadata(string path, FileAttributes attributes, long bytes, DateTime modified)
    {
        bool directory = attributes.HasFlag(FileAttributes.Directory);
        string name = Path.GetFileName(path);
        return new()
        {
            ["Name"] = name.Length > 0 ? name : path,
            ["Length"] = directory ? null : bytes,
            ["Extension"] = Path.GetExtension(path),
            ["FullName"] = path,
            ["LastWriteTime"] = modified,
            ["Attributes"] = attributes,
            ["PSIsContainer"] = directory,
            ["Exists"] = true,
            ["IsReadOnly"] = attributes.HasFlag(FileAttributes.ReadOnly)
        };
    }
}
