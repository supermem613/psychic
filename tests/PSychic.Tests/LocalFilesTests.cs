using System.Text;

namespace PSychic.Tests;

public sealed class LocalFilesTests
{
    [Fact]
    public void RejectsAmbiguousNamesAndRecognizesExplicitParentPaths()
    {
        string root = CreateFixture();
        try
        {
            string child = Directory.CreateDirectory(Path.Combine(root, "child")).FullName;
            File.WriteAllText(Path.Combine(root, "a.txt"), "local");
            var files = new LocalFiles(child);
            AssertSnapshot(files.Read(@"..\a.txt", default), "local");
            foreach (var path in new[] { "LPT\u00b9.txt", "COM2", "nul .log", @"\\.\pipe\a",
                @"\\?\C:\x", "C:foo", "a.txt ", ".\\path.\\x", "a:b", @"sub\..\NUL", "a.txt:ads" })
                Assert.Null(files.Resolve(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LocalJunctionsWorkInTheCurrentDirectoryAndExplicitPaths()
    {
        string root = CreateFixture();
        try
        {
            string child = Directory.CreateDirectory(Path.Combine(root, "data", "child")).FullName;
            string link = Path.Combine(root, "via-link");
            File.WriteAllText(Path.Combine(child, "LICENSE"), "MIT License\nsecond line");
            File.WriteAllText(Path.Combine(root, "parent.txt"), "logical parent");
            Junction(link, child);
            Junction(Path.Join(root, "chain"), link);
            using var session = new PreviewSession();
            async Task<string?> Preview(string directory, string input)
            {
                await session.Update(input, input.Length, directory, 10);
                return session.Result;
            }
            Assert.Equal("MIT License", await Preview(link, @"gc .\LICENSE"));
            Assert.Equal("MIT License", await Preview(root, @"gc via-link\LICENSE"));
            Assert.Equal("MIT License", await Preview(root, @"gc chain\LIC*"));
            Assert.Equal("parent.txt", await Preview(root, "gc par"));
            Assert.Equal("LICENSE", await Preview(root, @"ls via-link"));
            Assert.Equal("LICENSE", await Preview(link, "gci -r LIC*"));
            Assert.Equal("logical parent", await Preview(link, @"gc ..\parent.txt"));
            Assert.Equal("File not found", await Preview(link, @"gc .\missing.txt"));
            Assert.Equal(@"Move conflict: via-link\data", await Preview(root, "mv data via-link"));
            Assert.Null(await Preview(root, "rm -r via-link"));
            Assert.Null(await Preview(root, "mv via-link renamed"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void OnlyMountPointRecordsWithDriveSubstitutesAreCandidatesForLocalResolution()
    {
        // Mount-point record from fsutil for the drive-root junction in the reported path.
        byte[] data = Convert.FromHexString("030000A01A00000000000E00100000005C003F003F005C0050003A005C0000000000");
        Assert.Equal(@"P:\", LocalVolume.ParseJunction(data));
        Assert.Null(LocalVolume.ParseJunction(data.AsSpan(0, data.Length - 1)));
        data[0] = 0x0C; // IO_REPARSE_TAG_SYMLINK
        Assert.Null(LocalVolume.ParseJunction(data));
        data[0] = 3;
        Encoding.Unicode.GetBytes(@"UNC").CopyTo(data, 24);
        Assert.Null(LocalVolume.ParseJunction(data));
    }

    [Fact]
    public void BrokenAndCyclicJunctionsDoNotResolveEvenBeforeParentSegments()
    {
        string root = CreateFixture();
        try
        {
            string target = Directory.CreateDirectory(Path.Join(root, "target")).FullName;
            string link = Path.Join(root, "link");
            Junction(link, target);
            var files = new LocalFiles(root);
            Assert.True(files.Resolve("link")?.IsDirectory);
            Directory.Delete(target);
            Assert.Null(files.Resolve("link"));
            Assert.Null(files.Resolve(@"link\.."));
            Directory.Move(link, target);
            Assert.Null(files.Resolve("target"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RecursiveListingDoesNotFollowDiscoveredJunctionsEvenWithForce()
    {
        string root = CreateFixture();
        try
        {
            string child = Directory.CreateDirectory(Path.Combine(root, "child")).FullName;
            File.WriteAllText(Path.Combine(child, "file.txt"), "local");
            Junction(Path.Join(root, "via-link"), child);
            Junction(Path.Join(child, "back"), root);
            var files = new LocalFiles(root);
            var listing = files.List(root, "*", true, true, default);
            Assert.NotNull(listing);
            Assert.True(listing.Partial);
            Assert.Equal(1, listing.Files);
            Assert.Equal(1, listing.Directories);
            AssertSnapshot(files.Read(@"via-link\file.txt", default), "local");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Junction(string path, string target)
    {
        using var ps = System.Management.Automation.PowerShell.Create();
        ps.AddCommand("New-Item").AddParameter("ItemType", "Junction").AddParameter("Path", path)
            .AddParameter("Target", target).Invoke();
        Assert.False(ps.HadErrors, string.Join(Environment.NewLine, ps.Streams.Error));
    }

    [Fact]
    public void ReadsUtf8AndUtf16WithoutCreatingFiles()
    {
        string fixture = CreateFixture();
        try
        {
            string utf8 = Path.Combine(fixture, "utf8.txt");
            string utf16 = Path.Combine(fixture, "utf16.txt");
            File.WriteAllText(utf8, "hello utf8", new UTF8Encoding(false));
            File.WriteAllText(utf16, "hello utf16", new UnicodeEncoding(false, true));

            var files = new LocalFiles(fixture);
            FileSnapshot? first = files.Read("utf8.txt", CancellationToken.None);
            FileSnapshot? second = files.Read(utf16, CancellationToken.None);
            AssertSnapshot(first, "hello utf8");
            AssertSnapshot(second, "hello utf16");
            Assert.False(first!.Partial);
            Assert.False(second!.Partial);
            Assert.Equal(10, first.Bytes);
            Assert.Equal(24, second.Bytes);

            Assert.False(File.Exists(Path.Combine(fixture, "missing.txt")));
            Assert.Null(files.Read("missing.txt", CancellationToken.None));
            Assert.Null(files.Resolve(@"\\server\share\file.txt"));
            Assert.Null(files.Resolve(@"C:\safe.txt:stream"));
            Assert.Null(files.Resolve("C:relative.txt"));
            Assert.Null(files.Resolve(@"C:\safe\*.txt"));
        }
        finally
        {
            Directory.Delete(fixture, true);
        }
    }

    [Fact]
    public void ExcludesHiddenNamesAndSupportsWildcards()
    {
        string fixture = CreateFixture();
        try
        {
            File.WriteAllText(Path.Combine(fixture, "a.txt"), "a");
            File.WriteAllText(Path.Combine(fixture, "b.log"), "b");
            string hidden = Path.Combine(fixture, "hidden.txt");
            File.WriteAllText(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden);

            var files = new LocalFiles(fixture);
            DirectorySnapshot? plain = files.List(fixture, "*.txt", false, false, CancellationToken.None);
            Assert.NotNull(plain);
            Assert.Contains("a.txt", plain!.Names);
            Assert.DoesNotContain("hidden.txt", plain.Names);
            Assert.Equal(1, plain.Files);
            Assert.False(plain.Partial);

            DirectorySnapshot? forced = files.List(fixture, "*.txt", false, true, CancellationToken.None);
            Assert.NotNull(forced);
            Assert.Contains("hidden.txt", forced!.Names);
            Assert.Equal(2, forced.Files);

            string matched = Path.Combine(fixture, "match");
            Directory.CreateDirectory(matched);
            Directory.CreateDirectory(Path.Combine(matched, "empty"));
            File.WriteAllText(Path.Combine(matched, "one.txt"), "123");
            File.WriteAllText(Path.Combine(matched, "two.log"), "456");

            DirectorySnapshot? recursive = files.List(fixture, "match", true, false, CancellationToken.None);
            Assert.NotNull(recursive);
            Assert.Equal(2, recursive!.Files);
            Assert.Equal(2, recursive.Directories);
            Assert.Equal("123"u8.Length + "456"u8.Length, recursive.Bytes);
            Assert.Contains("match", recursive.Names);
            Assert.Contains("one.txt", recursive.Names);
            Assert.Contains("two.log", recursive.Names);
            Assert.Contains("empty", recursive.Names);

            DirectorySnapshot? wildcardDirectory = files.List(fixture, "m*", true, false, CancellationToken.None);
            Assert.NotNull(wildcardDirectory);
            Assert.True(wildcardDirectory!.Files >= 2);
        }
        finally
        {
            Directory.Delete(fixture, true);
        }
    }

    [Fact]
    public void MarksVisitedEntryCapAsPartial()
    {
        string fixture = CreateFixture();
        try
        {
            for (int i = 0; i < 1025; i++)
            {
                File.WriteAllText(Path.Combine(fixture, $"item-{i:D4}.txt"), "x");
            }

            var files = new LocalFiles(fixture);
            DirectorySnapshot? result = files.List(fixture, "*", false, false, CancellationToken.None);
            Assert.NotNull(result);
            Assert.True(result!.Partial);
            Assert.True(result.Files <= 1024);
            Assert.True(result.Names.Count <= 1024);
        }
        finally
        {
            Directory.Delete(fixture, true);
        }
    }

    [Fact]
    public void PreCanceledOperationsThrowCancellation()
    {
        string fixture = CreateFixture();
        try
        {
            string file = Path.Combine(fixture, "sample.txt");
            File.WriteAllText(file, "sample");
            var files = new LocalFiles(fixture);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();

            Assert.Throws<OperationCanceledException>(() => files.Read(file, canceled.Token));
            Assert.Throws<OperationCanceledException>(() => files.List(fixture, "*", true, true, canceled.Token));
        }
        finally
        {
            Directory.Delete(fixture, true);
        }
    }

    private static void AssertSnapshot(FileSnapshot? snapshot, string text)
    {
        Assert.NotNull(snapshot);
        Assert.Equal(text, snapshot!.Text);
    }

    private static string CreateFixture()
    {
        return Directory.CreateTempSubdirectory("PSychic-").FullName;
    }
}
