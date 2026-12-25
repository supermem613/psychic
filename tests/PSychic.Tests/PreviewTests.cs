namespace PSychic.Tests;

public sealed class PreviewTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("PSychic-").FullName;
    private readonly PreviewSession session = new();

    private async Task<string?> Preview(string input, int? cursor = null)
    {
        await session.Update(input, cursor ?? input.Length, root);
        return session.Result;
    }

    [Fact]
    public async Task GciRecursiveWildcardFiltersNamesAtEveryDepth()
    {
        var folder = Directory.CreateDirectory(Path.Join(root, "docs", "nested")).FullName;
        File.WriteAllText(Path.Join(folder, "report.txt"), "never display this");
        File.WriteAllText(Path.Join(folder, "ignore.csv"), "unrelated");
        File.WriteAllText(Path.Join(root, "other.log"), "unrelated");
        Assert.Equal(@"docs\nested\report.txt", await Preview("gci -r *.txt"));
        Assert.Equal(@"docs\nested\report.txt", await Preview("Get-ChildItem -Recurse *.txt"));
        Assert.Equal(@"nested\report.txt", await Preview(@"ls .\docs\*.txt -r"));
        Assert.Equal("No matches", await Preview("gci *.txt"));
        Assert.Null(await Preview("gci -r $HOME"));
        Assert.Null(await Preview("gci -r *.txt | Invoke-Expression"));
    }

    [Theory]
    [InlineData("ls -Directory", @"src\")]
    [InlineData("dir -ad", @"src\")]
    [InlineData("ls -File", "notes.txt")]
    [InlineData("gci -s -af -Filter *.json", @"src\a.json")]
    [InlineData("gci -Depth 0 -Filter *.json", "No matches")]
    [InlineData("gci -Depth 1 -Filter *.json", @"src\a.json")]
    [InlineData("gci -Depth 1 *.log", "No matches")]
    [InlineData("gci -Depth 2 *.log", @"src\sub\b.log")]
    [InlineData("gci -r -h", @"src\hidden.txt")]
    [InlineData("gci -ah -lp src", "hidden.txt")]
    [InlineData("ls -ar -File", "notes.txt")]
    [InlineData("gci -as -af -r", @"src\a.json")]
    [InlineData("gci -Directory notes.txt", "No matches")]
    [InlineData("ls -Name -ad", "src")]
    public async Task ListingFiltersResultsWithoutPruningParents(string command, string expected)
    {
        var src = Directory.CreateDirectory(Path.Join(root, "src")).FullName;
        var sub = Directory.CreateDirectory(Path.Join(src, "sub")).FullName;
        File.WriteAllText(Path.Join(sub, "b.log"), "private");
        File.WriteAllText(Path.Join(src, "a.json"), "private");
        File.SetAttributes(Path.Join(src, "a.json"), FileAttributes.System);
        File.WriteAllText(Path.Join(src, "hidden.txt"), "private");
        File.SetAttributes(Path.Join(src, "hidden.txt"), FileAttributes.Hidden);
        var notes = Path.Join(root, "notes.txt");
        File.WriteAllText(notes, "private");
        File.SetAttributes(notes, FileAttributes.ReadOnly);
        try { Assert.Equal(expected, await Preview(command)); }
        finally { File.SetAttributes(notes, FileAttributes.Normal); }
    }

    [Theory]
    [InlineData("gc -head 2 sample.log", "one", 2)]
    [InlineData("type sample.log -First 1", "one", 1)]
    [InlineData("cat -Tot 3 sample.log", "one", 3)]
    [InlineData("gc sample.log -Tail 2", "three", 2)]
    [InlineData("Get-Content -Last 1 -LP sample.log", "four", 1)]
    [InlineData("gc -Tail 20 sample.log", "one", 4)]
    [InlineData("gc -First 0 sample.log", "No lines", 1)]
    public async Task ContentWindowSelectsOnlyRequestedLines(string command, string expected, int height)
    {
        File.WriteAllText(Path.Join(root, "sample.log"), "one\r\ntwo\nthree\rfour\r\n");
        await session.Update(command, command.Length, root, 8);
        Assert.Equal((expected, height), (session.Result, session.Panel?.Height));
    }

    [Fact]
    public async Task LargeTailUsesTheEndOfTheFileWithoutAnIncompleteFirstLine()
    {
        string text = new string('x', 524288) + "\nend 1\r\nend 2\n";
        File.WriteAllText(Path.Join(root, "utf8.log"), text);
        File.WriteAllText(Path.Join(root, "utf16.log"), text, System.Text.Encoding.Unicode);
        Assert.Equal("end 1", await Preview("gc utf8.log -Tail 2"));
        Assert.Equal("end 2", await Preview("gc utf16.log -Last 1"));
        Assert.Equal("end 1  (...)", await Preview("gc utf8.log -Tail 3"));
    }

    [Fact]
    public async Task WildcardContentUsesPerFileWindowsAndOneSharedBudget()
    {
        var logs = Directory.CreateDirectory(Path.Join(root, "logs")).FullName;
        File.WriteAllText(Path.Join(logs, "z.txt"), "z-first\nz-last");
        File.WriteAllText(Path.Join(logs, "a.txt"), "a-first\na-last");
        File.WriteAllText(Path.Join(logs, "other.csv"), "ignore");
        File.WriteAllText(Path.Join(logs, "hide.txt"), "hidden");
        File.SetAttributes(Path.Join(logs, "hide.txt"), FileAttributes.Hidden);
        Directory.CreateDirectory(Path.Join(logs, "folder.txt"));
        Assert.Equal([" 1 \u2502 a-last", " 2 \u2502 z-last"], await Display(@"gc logs\*.txt -Last 1"));
        Assert.Equal([" 1 \u2502 a-first", " 2 \u2502 hidden", " 3 \u2502 z-first"], await Display(@"cat -Force -Head 1 logs\*.txt"));
        Assert.Equal("No matches", await Preview(@"type logs\*.none"));
        Assert.Null(await Preview(@"gc -LP logs\*.txt"));
        Assert.Null(await Preview(@"gc \\server\share\*.txt"));
        Assert.Null(await Preview(@"gc logs\*.txt | ConvertFrom-Json"));
        File.WriteAllText(Path.Join(logs, "a.txt"), "begin\n" + new string('x', 524288));
        Assert.Equal("begin  (...)", await Preview(@"gc -First 1 logs\*.txt"));
    }

    private async Task<string[]> Display(string command)
    {
        await session.Update(command, command.Length, root, 6);
        var blank = new System.Management.Automation.Host.BufferCell[6, 44];
        for (int y = 0; y < 6; y++)
            for (int x = 0; x < 44; x++)
                blank[y, x] = new(' ', ConsoleColor.Gray, ConsoleColor.Black,
                    System.Management.Automation.Host.BufferCellType.Complete);
        var cells = session.Panel?.Paint(blank);
        if (cells == null) return [];
        return Enumerable.Range(0, cells.GetLength(0)).Select(y =>
            new string(Enumerable.Range(0, cells.GetLength(1)).Select(x => cells[y, x].Character).ToArray()).TrimEnd()).ToArray();
    }

    [Fact]
    public async Task LsShowsOnlyLocalNamesAndHonorsTheSelectedPath()
    {
        var folder = Directory.CreateDirectory(Path.Join(root, "src")).FullName;
        File.WriteAllText(Path.Join(root, "notes.txt"), "private file text");
        File.WriteAllText(Path.Join(folder, "a.json"), """{"secret":true}""");
        File.WriteAllText(Path.Join(folder, "b.csv"), "name\nhidden");
        File.SetAttributes(Path.Join(folder, "b.csv"), FileAttributes.Hidden);
        Assert.Equal([@"src\", "notes.txt"], await Display("ls"));
        Assert.Equal(["a.json"], await Display(@"LS .\src"));
        Assert.Equal(["a.json", "b.csv"], await Display(@"Get-ChildItem .\src -Force"));
        Assert.Equal(["a.json"], await Display(@"ls .\src\*.json"));
        Assert.Equal(["notes.txt"], await Display(@"ls .\notes.txt"));
        Assert.Equal(["No matches"], await Display(@"ls .\src\*.log"));
        Assert.Empty(await Display(@"ls \\server\share\*.txt"));
        Assert.Empty(await Display(@"ls $HOME"));
        Assert.Empty(await Display(@"ls -Unsupported .\src"));
        Assert.Equal("private file text", File.ReadAllText(Path.Join(root, "notes.txt")));
    }

    [Fact]
    public async Task MissingLeafSuggestsOnlyVisibleSiblingPrefixesUntilAnExactRead()
    {
        string docs = Directory.CreateDirectory(Path.Join(root, "docs")).FullName;
        Directory.CreateDirectory(Path.Join(docs, "Licenses"));
        File.WriteAllText(Path.Join(docs, "LICENSE"), "File not found");
        File.WriteAllText(Path.Join(docs, "license.old"), "not requested");
        File.WriteAllText(Path.Join(docs, "public.txt"), "not a prefix");
        File.WriteAllText(Path.Join(docs, "lic-hidden"), "hidden");
        File.SetAttributes(Path.Join(docs, "lic-hidden"), FileAttributes.Hidden);
        File.WriteAllText(Path.Join(root, "lic-root"), "other directory");

        Assert.Equal(["\u203a Licenses\\", "\u203a LICENSE", "\u203a license.old"], await Display(@"gc .\docs\lIc"));
        Assert.Equal(["\u203a Licenses\\", "\u203a lic-hidden", "\u203a LICENSE", "\u203a license.old"], await Display(@"gc -Force docs\lic"));
        Assert.Equal([" 1 \u2502 File not found"], await Display(@"gc docs\LICENSE"));
        Assert.Equal(["! File not found"], await Display(@"gc docs\absent"));
        Assert.Equal(["No matches"], await Display(@"gc docs\absent*"));
    }

    [Fact]
    public async Task CompletionPrefixIsLiteralAndWorksThroughJsonReads()
    {
        File.WriteAllText(Path.Join(root, "[a].json"), "private");
        File.WriteAllText(Path.Join(root, "a.json"), "other");
        Assert.Equal(["\u203a [a].json"], await Display("Get-Content -LiteralPath '[a]'"));
        Assert.Equal(["\u203a a.json"], await Display("gc a | ConvertFrom-Json"));
    }

    [Fact]
    public async Task CompletionNamesAndHintsAreYellowButActualDataIsNot()
    {
        Directory.CreateDirectory(Path.Join(root, "licenses"));
        File.WriteAllText(Path.Join(root, "LICENSE"), "File not found\nsecond");
        File.WriteAllText(Path.Join(root, "data.json"), """{"name":"member not found"}""");
        File.WriteAllText(Path.Join(root, "names.csv"), "name\nAlice");

        async Task<ConsoleColor> Ink(string input, int row = 0, int column = 0)
        {
            await session.Update(input, input.Length, root, 4);
            var cells = session.Panel!.Paint(new System.Management.Automation.Host.BufferCell[4, 48], true)!;
            return cells[row, column].ForegroundColor;
        }
        Assert.Equal(ConsoleColor.Yellow, await Ink("mkdir new-folder"));
        Assert.Equal(ConsoleColor.Yellow, await Ink("gc lic", 1));
        Assert.Equal(ConsoleColor.Yellow, await Ink("gc lic"));
        Assert.Equal(ConsoleColor.Gray, await Ink("gc LICENSE", column: 5));
        Assert.Equal(ConsoleColor.Yellow, await Ink("gc missing"));
        Assert.Equal(ConsoleColor.Yellow, await Ink("gc *.none"));
        Assert.Equal(ConsoleColor.Cyan, await Ink("ls licenses*"));
        Assert.Equal(ConsoleColor.Gray, await Ink("ls LICENSE"));
        Assert.Equal(ConsoleColor.Gray, await Ink("ipcsv names.csv"));
        Assert.Equal(ConsoleColor.Gray, await Ink("(gc data.json | ConvertFrom-Json).name"));
        Assert.Equal(ConsoleColor.Yellow, await Ink("(gc data.json | ConvertFrom-Json).missing"));
    }

    [Fact]
    public async Task EmptyJsonValueStillShowsThePartialReadHint()
    {
        File.WriteAllText(Path.Join(root, "data.json"), """{"name":""}""" + new string(' ', 524288));
        Assert.Equal(["(...)"], await Display("(gc data.json | ConvertFrom-Json).name"));
    }

    [Fact]
    public async Task MissingReadShowsOnlyConfirmedLocalErrors()
    {
        Assert.Equal("File not found", await Preview(@"Get-Content .\missing.txt"));
        Assert.Equal("Path not found", await Preview(@"Get-Content .\absent\file.txt"));
        Assert.Equal("Expected a file, found a directory", await Preview(@"Get-Content ."));
        Assert.Null(await Preview(@"code .\missing.txt"));
        Assert.Null(await Preview(@"Get-Content \\server\share\missing.txt"));
        Assert.Null(await Preview(@"Get-Content .\NUL"));
        Assert.Null(await Preview(@"Get-Content $env:MISSING"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public async Task NumberedBlankRowsCanOutgrowTheSerializedRequest()
    {
        const string line = "Get-Content blank.txt";
        File.WriteAllText(Path.Join(root, "blank.txt"), new string('\n', 200));
        await session.Update(line, line.Length, root, 200);
        Assert.Equal(200, session.Panel?.Height);
        Assert.Equal("", session.Panel?.Summary);
    }

    [Fact]
    public async Task CreationShortcutsEstimateOnlyTheLiteralTarget()
    {
        var folder = Directory.CreateDirectory(Path.Join(root, "existing")).FullName;
        File.WriteAllText(Path.Join(folder, "item.txt"), "keep");
        Assert.Equal("New directory: available", await Preview("mkdir test"));
        Assert.Equal("New directory: conflict", await Preview("md existing"));
        Assert.Equal("New file: conflict", await Preview("ni -Path existing -Name item.txt -Type File"));
        Assert.Equal("New directory: available", await Preview("New-Item -Name test -Type Directory"));
        Assert.Null(await Preview(@"ni -Name ..\outside"));
        Assert.Null(await Preview("md -Type File test"));
        Assert.Null(await Preview("mkdir $env:TEMP"));
        Assert.False(Directory.Exists(Path.Join(root, "test")));
        Assert.Equal("keep", File.ReadAllText(Path.Join(folder, "item.txt")));
    }

    [Fact]
    public async Task MoveAndNewShowOnlyDestinationAndConflicts()
    {
        string source = Path.Join(root, "file.txt");
        File.WriteAllText(source, "private");
        var folder = Directory.CreateDirectory(Path.Join(root, "target")).FullName;
        Assert.Equal(@"Move estimate: target\file.txt", await Preview(@"Move-Item .\file.txt .\target"));
        Assert.Equal("New file: conflict", await Preview(@"New-Item .\file.txt"));
        Assert.Equal("New directory: conflict", await Preview(@"New-Item .\target -ItemType Directory"));
        Assert.Equal("New directory: available", await Preview(@"New-Item .\new -ItemType Directory"));
        Assert.False(Directory.Exists(Path.Join(root, "new")));
        Assert.Empty(Directory.GetFileSystemEntries(folder));
        File.WriteAllText(Path.Join(folder, "file.txt"), "second private");
        Assert.Equal(@"Move conflict: target\file.txt", await Preview(@"Move-Item .\file.txt .\target"));
        Assert.Equal("private", File.ReadAllText(source));
        Assert.Equal("second private", File.ReadAllText(Path.Join(folder, "file.txt")));
    }

    [Fact]
    public async Task SetContentHidesBothSidesAndShowsSeparateChangedLines()
    {
        string source = Path.Join(root, "a.txt");
        const string original = "old\r\nstable\r\nsecret\r\n";
        File.WriteAllText(source, original);
        Assert.Equal("changed: old lines 1-1, 3-3 (2), new lines 1-1, 3-3 (2)",
            await Preview("Set-Content .\\a.txt 'new\r\nstable\r\nother'"));
        Assert.Equal("unchanged", await Preview("Set-Content .\\a.txt 'old\r\nstable\r\nsecret'"));
        Assert.Equal("changed: old lines none (0), new lines 1-1 (1)",
            await Preview("Set-Content .\\missing 'secret'"));
        Assert.False(File.Exists(Path.Join(root, "missing")));
        Assert.Equal(original, File.ReadAllText(source));
    }

    [Fact]
    public async Task WildcardAndRecursiveEstimatesMarkRestrictedEntries()
    {
        string logs = Directory.CreateDirectory(Path.Join(root, "logs")).FullName;
        string path = Path.Join(logs, "a.txt");
        File.WriteAllText(path, "one");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            const string wildcard = "Remove estimate: 1 file, 0 directories, 3 logical bytes";
            const string recursive = "Remove estimate: 1 file, 1 directory, 3 logical bytes";
            Assert.Equal("(...) " + wildcard, await Preview(@"Remove-Item .\logs\*.txt"));
            Assert.Equal("(...) " + recursive, await Preview(@"Remove-Item .\logs -Recurse"));
            Assert.Equal(wildcard, await Preview(@"Remove-Item .\logs\*.txt -Force"));
            Assert.Equal(recursive, await Preview(@"Remove-Item .\logs -Recurse -Force"));
            Assert.Equal("one", File.ReadAllText(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }

    [Fact]
    public async Task RemovalCountsOnlyMatchingEntriesAndNeverDeletes()
    {
        string sub = Directory.CreateDirectory(Path.Join(root, "logs")).FullName;
        File.WriteAllText(Path.Join(root, "[entry].txt"), "abc");
        File.WriteAllText(Path.Join(sub, "b.txt"), "defg");
        File.WriteAllText(Path.Join(sub, "c.log"), "xyz");
        Assert.Equal("Remove estimate: 1 file, 0 directories, 3 logical bytes",
            await Preview(@"Remove-Item -LiteralPath '.\[entry].txt'"));
        Assert.Equal("Remove estimate: 1 file, 0 directories, 3 logical bytes",
            await Preview(@"Remove-Item .\*.txt"));
        Assert.Equal("Remove estimate: 2 files, 1 directory, 7 logical bytes",
            await Preview(@"Remove-Item .\logs -Recurse"));
        Assert.Equal("Remove estimate: 3 files, 1 directory, 10 logical bytes",
            await Preview(@"Remove-Item .\* -Recurse"));
        Assert.Equal("(...) Remove estimate: 0 files, 1 directory, 0 logical bytes",
            await Preview(@"Remove-Item .\logs"));
        Assert.Equal("abc", File.ReadAllText(Path.Join(root, "[entry].txt")));
        Assert.Equal("defg", File.ReadAllText(Path.Join(sub, "b.txt")));
        Assert.Equal("xyz", File.ReadAllText(Path.Join(sub, "c.log")));
    }

    [Fact]
    public async Task CursorSelectsStructureAndNeverRunsScript()
    {
        File.WriteAllText(Path.Join(root, "notes.log"), "secret\nnext");
        string marker = Path.Join(root, "ran.txt");
        File.WriteAllText(Path.Join(root, "read.ps1"), $"function Get-ItemName {{ }}\nSet-Content '{marker}' 'ran'");
        const string line = @"code .\notes.log .\read.ps1";
        Assert.Equal("bytes: 11; lines: 2", await Preview(line, 9));
        Assert.Equal("functions: Get-ItemName", await Preview(line));
        Assert.False(File.Exists(marker));
        Assert.Equal("secret", await Preview(@"Get-Content .\notes.log"));
        Assert.Equal("2 files, 0 directories", await Preview(@"code ."));
    }

    [Theory]
    [InlineData("people.csv", "name,note\nAlice,private", "headings: name, note")]
    [InlineData("people.yaml", "name: private\nage: 35", "top-level keys: name, age")]
    [InlineData("people.xml", "<doc><name>private</name></doc>", "root: doc; children: name")]
    [InlineData("people.json", "{\"name\":", "malformed data")]
    public async Task PathOnlyShowsStructure(string file, string content, string summary)
    {
        File.WriteAllText(Path.Join(root, file), content);
        Assert.Equal(summary, await Preview("code " + file));
    }

    [Fact]
    public async Task ReadsCsvAndMarksTruncatedFiles()
    {
        File.WriteAllText(Path.Join(root, "people.csv"), "name,note\n\"Doe, Jane\",private");
        Assert.Equal("name: Doe, Jane; note: private", await Preview(@"Import-Csv .\people.csv"));
        File.WriteAllText(Path.Join(root, "a.log"), "line 1\n" + new string('a', 524288));
        Assert.Equal("line 1  (...)", await Preview(@"Get-Content .\a.log"));
    }

    [Fact]
    public async Task ValuesAppearOnlyForExplicitReads()
    {
        const string json = """{"scripts":{"test":"run tests"},"private":"never show this"}""";
        File.WriteAllText(Path.Join(root, "package.json"), json);
        Assert.Equal("object keys: scripts, private", await Preview(@".\package.json"));
        Assert.Equal("run tests", await Preview(@"(Get-Content .\package.json -Raw | ConvertFrom-Json).scripts.test"));
        Assert.Null(await Preview(@"Get-Content $(Get-Location)"));
        Assert.Equal(json, File.ReadAllText(Path.Join(root, "package.json")));
    }

    public void Dispose()
    {
        session.Dispose();
        Directory.Delete(root, true);
    }
}
