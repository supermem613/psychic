using System.IO.Enumeration;
using System.Text;

namespace PSychic;

internal sealed record FileSnapshot(string Text, long Bytes, bool Partial);
internal sealed record DirectorySnapshot(IReadOnlyList<string> Names, int Files, int Directories, long Bytes, bool Partial);
internal sealed record LocalPath(string FullName, string DeviceName, FileAttributes? Attributes, bool IsJunction = false)
{
    public bool IsDirectory => Attributes?.HasFlag(FileAttributes.Directory) == true;
    public bool Exists => Attributes != null;
}

internal sealed class LocalFiles(string directory)
{
    // Largest measured project.assets.json: 347,360 bytes. Test output tree: 626 entries.
    internal const int ReadLimit = 512 * 1024;
    private const int VisitLimit = 1024;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnData = (FileAttributes)0x400000;
    internal const FileAttributes Excluded = FileAttributes.ReparsePoint | FileAttributes.Offline |
        FileAttributes.Device | RecallOnOpen | RecallOnData;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal LocalPath? Resolve(string path) => Resolve(path, out _);

    internal LocalPath? Resolve(string path, out bool missingParent)
    {
        missingParent = false;
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('~') || path.StartsWith('/') ||
            path.StartsWith('\\') || (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))) return null;
        string raw = Path.IsPathFullyQualified(path) ? path : Path.Join(directory, path);
        int remaining = 63; // Windows limits a path to 63 reparse points, including nested targets.
        try { return ResolveLocal(raw, ref remaining, out missingParent); }
        catch (Exception ex) when (Ineligible(ex)) { return null; }
    }

    private static LocalPath? ResolveLocal(string raw, ref int remaining, out bool missingParent)
    {
        missingParent = false;
        if (raw.Length < 3 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':' || raw[2] is not ('\\' or '/'))
            return null;
        string[] parts = raw[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is not ("." or "..") && !ValidName(p))) return null;
        var device = LocalVolume.Device(raw[..2]);
        if (device == null) return null;
        using var root = LocalVolume.Open(device + "\\", false, out _);
        if (root == null || (File.GetAttributes(root) & Excluded) != 0) return null;
        var current = new LocalPath(raw[..2] + "\\", device + "\\", FileAttributes.Directory);
        // PowerShell resolves .. against the logical path, not the junction's target directory.
        var parents = new Stack<LocalPath>();
        for (int i = 0; i < parts.Length; i++)
        {
            if (!current.IsDirectory) return null;
            if (parts[i] == ".") continue;
            if (parts[i] == "..")
            {
                if (!parents.TryPop(out current)) return null;
                continue;
            }
            parents.Push(current);
            string full = Path.Join(current.FullName, parts[i]);
            string name = Path.Join(current.DeviceName, parts[i]);
            using var handle = LocalVolume.Open(name, false, out bool missing);
            if (handle == null)
            {
                if (!missing) return null;
                if (i == parts.Length - 1) return new(full, name, null);
                missingParent = !parts.AsSpan(i + 1).Contains("..");
                return null;
            }
            var attrs = File.GetAttributes(handle);
            if ((attrs & Excluded) == 0)
            {
                current = new(full, name, attrs);
                continue;
            }
            if ((attrs & (Excluded | FileAttributes.Directory)) != (FileAttributes.ReparsePoint | FileAttributes.Directory) ||
                remaining-- == 0 || LocalVolume.JunctionTarget(handle) is not { } target ||
                ResolveLocal(target, ref remaining, out _) is not { IsDirectory: true } resolved) return null;
            current = new(full, resolved.DeviceName, resolved.Attributes, IsJunction: true);
        }
        return current;
    }

    private static bool ValidName(string name)
    {
        if (name.EndsWith(' ') || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) != -1)
            return false;
        string stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789\u00b9\u00b2\u00b3".Contains(stem[3]));
    }

    internal FileSnapshot? Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Resolve(path) is { } item ? Read(item, token) : null;
    }

    internal static FileSnapshot? Read(LocalPath item, CancellationToken token, LineWindow? lines = null)
    {
        int remaining = ReadLimit;
        return Read(item, token, lines, ref remaining);
    }

    private static FileSnapshot? Read(LocalPath item, CancellationToken token, LineWindow? lines, ref int remaining)
    {
        if (!item.Exists || item.IsDirectory || remaining <= 0) return null;
        try
        {
            token.ThrowIfCancellationRequested();
            using var handle = LocalVolume.Open(item.DeviceName, true, out _);
            if (handle == null || (File.GetAttributes(handle) & (Excluded | FileAttributes.Directory)) != 0)
                return null;
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1);
            long size = stream.Length;
            int length = (int)Math.Min(size, remaining);
            remaining -= length;
            var bytes = new byte[length];
            // Four bytes distinguish the UTF-32 BOM from UTF-16. Count them in the same read budget.
            bool suffix = lines is { Tail: true } && size > length;
            if (suffix && length <= 4) return null;
            stream.ReadExactly(bytes.AsSpan(0, suffix ? 4 : length));
            token.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> data = bytes;
            if (data.StartsWith(Encoding.UTF32.Preamble) || data.StartsWith([ (byte)0, (byte)0, (byte)254, (byte)255 ]))
                return null;
            Encoding encoding = data.StartsWith(Encoding.Unicode.Preamble) ? new UnicodeEncoding(false, true, true)
                : data.StartsWith(Encoding.BigEndianUnicode.Preamble) ? new UnicodeEncoding(true, true, true) : Utf8;
            if (suffix)
            {
                int take = length - 4;
                if (encoding != Utf8)
                {
                    if (size % 2 != 0) return null;
                    take -= take % 2;
                }
                stream.Position = size - take;
                stream.ReadExactly(bytes.AsSpan(0, take));
                data = bytes.AsSpan(0, take);
                if (encoding == Utf8)
                {
                    while (!data.IsEmpty && (data[0] & 0xc0) == 0x80) data = data[1..];
                }
                else if (data.Length >= 2 && (data[encoding.CodePage == Encoding.Unicode.CodePage ? 1 : 0] & 0xfc) == 0xdc)
                    data = data[2..];
            }
            else if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
            else if (encoding != Utf8) data = data[2..];
            if (stream.Length != size) return null;
            bool partial = size > length;
            var chars = new char[encoding.GetMaxCharCount(data.Length)];
            int n = encoding.GetDecoder().GetChars(data, chars, flush: suffix || !partial);
            if (chars.AsSpan(0, n).Contains('\0')) return null;
            string text = new(chars, 0, n);
            if (lines is { } window) text = SelectLines(text, window, ref partial);
            return new(text, size, partial);
        }
        catch (Exception ex) when (Ineligible(ex)) { return null; }
    }

    private static string SelectLines(string text, LineWindow window, ref bool partial)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (window.Tail)
        {
            // A bounded suffix can start in the middle of a record.
            if (partial)
            {
                int first = text.IndexOf('\n');
                if (first < 0) return "";
                text = text[(first + 1)..];
            }
            int start = text.Length;
            for (uint i = 0; i < window.Count; i++)
            {
                if (start == 0) return text;
                int end = text[start - 1] == '\n' ? start - 1 : start;
                start = text.AsSpan(0, end).LastIndexOf('\n') + 1;
            }
            partial = false;
            return text[start..];
        }
        int offset = 0;
        for (uint i = 0; i < window.Count; i++)
        {
            int next = text.IndexOf('\n', offset);
            if (next < 0) return text;
            offset = next + 1;
        }
        partial = false;
        return text[..offset];
    }

    internal FileSnapshot? ReadMatches(Plan plan, out bool matched, CancellationToken token)
    {
        matched = false;
        string? parent = Path.GetDirectoryName(plan.Path);
        if (string.IsNullOrEmpty(parent)) parent = ".";
        var entries = List(parent, Path.GetFileName(plan.Path), false, plan.Force, token,
            listing: plan.Listing with { FilesOnly = true });
        if (entries == null) return null;
        matched = entries.Files > 0;
        bool partial = entries.Partial;
        int remaining = ReadLimit;
        var text = new StringBuilder();
        foreach (string name in entries.Names.Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (plan.Lines is { Count: 0 }) break;
            if (remaining == 0)
            {
                partial = true;
                break;
            }
            var path = Resolve(Path.Join(parent, name));
            if (path is not { Exists: true, IsDirectory: false } ||
                !Visible(path.Attributes!.Value, plan.Force, plan.Listing) ||
                Read(path, token, plan.Lines, ref remaining) is not { } file)
            {
                partial = true;
                continue;
            }
            partial |= file.Partial;
            text.Append(file.Text);
            if (file.Text.Length != 0 && !file.Text.EndsWith('\n')) text.Append('\n');
        }
        return new(text.ToString(), ReadLimit - remaining, partial);
    }

    internal DirectorySnapshot? Matches(Plan plan, CancellationToken token, List<ReadRow>? metadata = null)
    {
        string leaf = Path.GetFileName(plan.Path);
        if (leaf.IndexOfAny(['*', '?']) >= 0)
        {
            string? parent = Path.GetDirectoryName(plan.Path);
            return List(string.IsNullOrEmpty(parent) ? "." : parent, leaf, plan.Recurse, plan.Force, token,
                removal: plan.Op == "remove", listing: plan.Op == "list" ? plan.Listing : null, metadata: metadata);
        }
        if (Resolve(plan.Path) is not { Exists: true } item) return null;
        if (plan.Op == "list")
        {
            if (item.IsDirectory) return List(plan.Path, "*", plan.Recurse, plan.Force, token, listing: plan.Listing, metadata: metadata);
            string name = Path.GetFileName(item.FullName);
            var attributes = item.Attributes!.Value;
            if (!Visible(attributes, plan.Force, plan.Listing) || !Selected(name, attributes, plan.Listing))
                return new([], 0, 0, 0, false);
            if (metadata != null)
            {
                if (FileReads.ItemRow(item, token) is not { } row) return null;
                metadata.Add(row);
            }
            return new([name], 1, 0, 0, false);
        }
        if (item.IsJunction || Path.GetDirectoryName(item.FullName) == null) return null;
        bool restricted = !plan.Force && (item.Attributes & (FileAttributes.Hidden | FileAttributes.ReadOnly)) != 0;
        if (item.IsDirectory)
        {
            if (!plan.Recurse) return new([], 0, 1, 0, true);
            var contents = List(plan.Path, "*", true, plan.Force, token, removal: true);
            return contents == null ? null : contents with
            {
                Directories = contents.Directories + 1, Partial = contents.Partial || restricted
            };
        }
        try
        {
            using var handle = LocalVolume.Open(item.DeviceName, false, out _);
            if (handle == null || (File.GetAttributes(handle) & (Excluded | FileAttributes.Directory)) != 0)
                return null;
            return new([], 1, 0, RandomAccess.GetLength(handle), restricted);
        }
        catch (Exception ex) when (Ineligible(ex)) { return null; }
    }

    private static bool Visible(FileAttributes attributes, bool force, ListingOptions options) =>
        force || options.Required.HasFlag(FileAttributes.Hidden) || !attributes.HasFlag(FileAttributes.Hidden);

    private static bool Selected(string name, FileAttributes attributes, ListingOptions options) =>
        (attributes & options.Required) == options.Required &&
        !(options.FilesOnly && attributes.HasFlag(FileAttributes.Directory)) &&
        (options.Filter == null || FileSystemName.MatchesSimpleExpression(options.Filter, name));

    internal DirectorySnapshot? Completions(LocalPath missing, bool force, CancellationToken token) =>
        Path.GetDirectoryName(missing.FullName) is { } parent
            ? List(parent, "*", false, force, token, listing: new ListingOptions(),
                prefix: Path.GetFileName(missing.FullName))
            : null;

    internal DirectorySnapshot? List(string path, string pattern, bool recurse, bool force, CancellationToken token,
        bool removal = false, ListingOptions? listing = null, string? prefix = null, List<ReadRow>? metadata = null)
    {
        token.ThrowIfCancellationRequested();
        if (pattern.Length == 0 || pattern.IndexOfAny(['\\', '/', ':', '[', ']']) >= 0 ||
            Resolve(path) is not { IsDirectory: true } root) return null;
        var names = new List<string>();
        var options = listing.GetValueOrDefault();
        var pending = new Stack<(string Path, string Pattern, string Relative, uint Depth)>();
        pending.Push((root.DeviceName, pattern, "", 0));
        int files = 0, directories = 0, visited = 0;
        long bytes = 0;
        bool partial = false;
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var handle = LocalVolume.Open(current.Path, true, out _);
                if (handle == null || (File.GetAttributes(handle) & (Excluded | FileAttributes.Directory)) != FileAttributes.Directory)
                {
                    if (current.Path == root.DeviceName) return null;
                    partial = true;
                    continue;
                }
                foreach (var entry in LocalVolume.Entries(handle))
                {
                    token.ThrowIfCancellationRequested();
                    if (++visited > VisitLimit) return new(names, files, directories, bytes, true);
                    if (prefix != null && !entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((entry.Attributes & Excluded) != 0 || !ValidName(entry.Name))
                    {
                        partial = true;
                        continue;
                    }
                    bool matched = FileSystemName.MatchesSimpleExpression(current.Pattern, entry.Name);
                    // Removal descends only through matched directories. A listing filters at every depth.
                    if (listing == null && !matched) continue;
                    if (!Visible(entry.Attributes, force, options))
                    {
                        if (removal) partial = true;
                        continue;
                    }
                    if (removal && !force && entry.Attributes.HasFlag(FileAttributes.ReadOnly)) partial = true;
                    bool isDirectory = entry.Attributes.HasFlag(FileAttributes.Directory);
                    string relative = Path.Join(current.Relative, entry.Name);
                    if (isDirectory && recurse && current.Depth < (options.Depth ?? uint.MaxValue))
                        pending.Push((Path.Join(current.Path, entry.Name), listing != null ? pattern : "*",
                            relative, current.Depth + 1));
                    if (!matched || !Selected(entry.Name, entry.Attributes, options)) continue;
                    names.Add(listing == null ? entry.Name : isDirectory && !options.NameOnly ? relative + "\\" : relative);
                    metadata?.Add(FileReads.Metadata(Path.Join(root.FullName, relative), entry.Attributes,
                        entry.Bytes, DateTime.FromFileTime(entry.LastWrite)));
                    if (isDirectory)
                    {
                        directories++;
                    }
                    else
                    {
                        files++;
                        bytes = checked(bytes + entry.Bytes);
                    }
                }
            }
            catch (Exception ex) when (Ineligible(ex) || ex is OverflowException)
            {
                if (current.Path == root.DeviceName) return null;
                partial = true;
            }
        }
        return new(names, files, directories, bytes, partial);
    }

    private static bool Ineligible(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
