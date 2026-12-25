using System.Security.Cryptography;
using System.Text;

namespace PSychic.Tests;

public sealed class FileReadTests
{
    [Fact]
    public void HashItemListAndTextReadRealFixtures()
    {
        string root = Directory.CreateTempSubdirectory("PSychic-file-read-").FullName;
        try
        {
            string file = Path.Join(root, "known.txt");
            File.WriteAllText(file, "hello", new UTF8Encoding(false));

            var hash = FileReads.Read(PlanWith("hash", ("path", [file]), ("algorithm", ["SHA256"])), root, default);
            Assert.NotNull(hash);
            Assert.Equal(Convert.ToHexString(SHA256.HashData("hello"u8)),
                hash!.Rows[0].Text("Hash"));

            var item = FileReads.Read(PlanWith("item", ("literalpath", [file])), root, default);
            Assert.NotNull(item);
            Assert.Equal(5L, item!.Rows[0]["Length"]);
            Assert.Equal(file, item.Rows[0].Text("FullName"));
            Assert.Equal("known.txt", item.Rows[0].Text("Name"));
            Assert.Equal(File.GetLastWriteTime(file), item.Rows[0]["LastWriteTime"]);

            var property = FileReads.Read(PlanWith("property", ("literalpath", [file]),
                ("name", ["Length", "Extension"])), root, default);
            Assert.NotNull(property);
            Assert.Equal(5L, property!.Rows[0]["Length"]);
            Assert.Equal(".txt", property.Rows[0].Text("Extension"));

            var list = FileReads.Read(new Plan("list", root), root, default);
            Assert.NotNull(list);
            Assert.Contains(list!.Rows, row => row.Text("Name") == "known.txt" && (long?)row["Length"] == 5L);

            var text = FileReads.Read(new Plan("text", file), root, default);
            Assert.NotNull(text);
            Assert.Equal(["Line"], text!.Columns);
            Assert.Equal("1", text.Rows[0].Text("LineNumber"));
            Assert.Equal("hello", text.Rows[0].Text("Line"));
            Assert.Equal(5, text.Rows[0]["Length"]);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void DeclinesOversizedHashAndSupportsReadPathOperations()
    {
        string root = Directory.CreateTempSubdirectory("PSychic-file-read-").FullName;
        try
        {
            string file = Path.Join(root, "large.bin");
            using (var stream = File.Create(file))
                stream.SetLength(512 * 1024 + 1);

            var hash = FileReads.Read(PlanWith("hash", ("literalpath", [file])), root, default);
            Assert.True(hash == null || hash.Hint != null);

            var test = FileReads.Read(PlanWith("test", ("literalpath", [file]),
                ("pathtype", ["leaf"])), root, default);
            Assert.NotNull(test);
            Assert.Equal(true, test!.Rows[0]["Exists"]);

            var join = FileReads.Read(PlanWith("join", ("path", ["child"]),
                ("childpath", ["leaf.txt"])), root, default);
            Assert.Equal(Path.Join("child", "leaf.txt"), join?.Rows[0].Text("Path"));

            var split = FileReads.Read(PlanWith("split", ("literalpath", [file]),
                ("leafbase", [])), root, default);
            Assert.Equal("large", split?.Rows[0].Text("Value"));

            var resolve = FileReads.Read(PlanWith("resolve", ("literalpath", [file]),
                ("relative", [])), root, default);
            Assert.Equal(@".\large.bin", resolve?.Rows[0].Text("Path"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SearchAndAclUseValidatedHandleReads()
    {
        string root = Directory.CreateTempSubdirectory("PSychic-file-read-").FullName;
        try
        {
            string file = Path.Join(root, "lines.txt");
            File.WriteAllText(file, "Alpha\nbeta\nALPHABET", new UTF8Encoding(false));

            var search = FileReads.Read(PlanWith("search", ("path", [file]),
                ("pattern", ["Alpha"]), ("casesensitive", [])), root, default);
            Assert.NotNull(search);
            Assert.Equal("Alpha", Assert.Single(search.Rows).Text("Line"));
            Assert.Equal("1", search.Rows[0].Text("LineNumber"));
            Assert.DoesNotContain(search.Rows, row => row.Text("Line") == "beta");

            if (OperatingSystem.IsWindows())
            {
                var acl = FileReads.Read(PlanWith("acl", ("literalpath", [file])), root, default);
                Assert.NotNull(acl);
                Assert.StartsWith("S-", acl!.Rows[0].Text("Owner"));
                Assert.NotEmpty(acl.Rows[0].Text("Permissions"));
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ParentAndJunctionResolutionStayLocal()
    {
        string root = Directory.CreateTempSubdirectory("PSychic-file-read-").FullName;
        try
        {
            string child = Directory.CreateDirectory(Path.Join(root, "child")).FullName;
            string file = Path.Join(child, "parent.txt");
            File.WriteAllText(file, "parent");

            var item = FileReads.Read(PlanWith("item", ("literalpath", [@"..\child\parent.txt"])), child, default);
            Assert.NotNull(item);
            Assert.Equal(file, item!.Rows[0].Text("FullName"));

            if (OperatingSystem.IsWindows())
            {
                string link = Path.Join(root, "link");
                using var ps = System.Management.Automation.PowerShell.Create();
                ps.AddCommand("New-Item").AddParameter("ItemType", "Junction").AddParameter("Path", link)
                    .AddParameter("Target", child).Invoke();
                Assert.False(ps.HadErrors, string.Join(Environment.NewLine, ps.Streams.Error));

                var linked = FileReads.Read(PlanWith("item", ("literalpath", [Path.Join(link, "parent.txt")])),
                    root, default);
                Assert.NotNull(linked);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static Plan PlanWith(string op, params (string Name, string[] Values)[] arguments)
    {
        var values = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, list) in arguments) values.Add(name, list);
        return new Plan(op, "") { Read = new ReadStep(op, values) };
    }
}
