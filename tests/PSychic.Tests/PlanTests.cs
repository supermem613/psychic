namespace PSychic.Tests;

public sealed class PlanTests
{
    [Theory]
    [InlineData(@".\config.json", "structure", @".\config.json", "")]
    [InlineData(@"'.\a b.json'", "structure", @".\a b.json", "")]
    [InlineData(@"code '.\a b.json'", "structure", @".\a b.json", "")]
    [InlineData(@"Get-Content -Raw .\config.txt", "text", @".\config.txt", "")]
    [InlineData(@"gc -LP '.\housing.txt'", "text", @".\housing.txt", "")]
    [InlineData("mkdir 'housing'", "new", "housing", "Directory")]
    [InlineData(@"(Get-Content .\package.json -Raw | ConvertFrom-Json).scripts.test", "json", @".\package.json", "scripts.test")]
    [InlineData(@"Import-Csv .\people.csv", "csv", @".\people.csv", "")]
    [InlineData(@"Remove-Item .\logs\* -Recurse -Force", "remove", @".\logs\*", "")]
    [InlineData(@"New-Item -ItemType Directory -Path .\folder", "new", @".\folder", "Directory")]
    [InlineData(@"Move-Item -Path .\a -Destination .\b", "move", @".\a", @".\b")]
    [InlineData(@"Set-Content .\a.txt -Value 'new text'", "diff", @".\a.txt", "new text")]
    public void RecognizesLiteralCommands(string input, string op, string path, string argument)
    {
        var plan = Plan.Parse(input, input.Length);
        Assert.Equal((op, path, argument), (plan?.Op, plan?.Path, plan?.Argument));
    }

    [Fact]
    public void RecognizesRecursiveListingWithoutExecutingAnAlias()
    {
        const string command = "gci -r *.txt";
        Assert.Equal(new Plan("list", "*.txt", Recurse: true), Plan.Parse(command, command.Length));
    }

    [Theory]
    [InlineData("dir -s *.txt", "Get-ChildItem -Recurse *.txt")]
    [InlineData("LS -rec -LP .", "Get-ChildItem -Recurse -LiteralPath .")]
    [InlineData("gc -PSPath '[a]' -Ra", "Get-Content -LiteralPath '[a]' -Raw")]
    [InlineData("CAT -lp a", "Get-Content a")]
    [InlineData("(type x | ConvertFrom-Json).name", "(Get-Content x | ConvertFrom-Json).name")]
    [InlineData("ipcsv -LP a", "Import-Csv -LiteralPath a")]
    [InlineData("rm -r -Force logs", "Remove-Item -Recurse -Force logs")]
    [InlineData("ri -LP a", "Remove-Item a")]
    [InlineData("del a", "Remove-Item a")]
    [InlineData("erase a", "Remove-Item a")]
    [InlineData("rd a", "Remove-Item a")]
    [InlineData("rmdir a", "Remove-Item a")]
    [InlineData("mi -LP a -Dest b", "Move-Item a b")]
    [InlineData("move a b", "Move-Item a b")]
    [InlineData("mv a b", "Move-Item a b")]
    [InlineData("ni -Type Directory x", "New-Item -ItemType Directory x")]
    [InlineData("Set-Content -LP a -Val text", "Set-Content a text")]
    public void NormalizesBuiltInForms(string input, string canonical)
    {
        var expected = Assert.IsType<Plan>(Plan.Parse(canonical, canonical.Length));
        Assert.Equal(expected, Plan.Parse(input, input.Length));
    }

    [Fact]
    public void PicksOnlyThePathAtTheCursor()
    {
        const string input = @"code .\one.txt .\two.txt";
        Assert.Equal(@".\one.txt", Plan.Parse(input, 8)?.Path);
        Assert.Equal(@".\two.txt", Plan.Parse(input, input.Length)?.Path);
        Assert.Null(Plan.Parse(input, 2));
    }

    [Theory]
    [InlineData(@"Get-Content $env:TEMP")]
    [InlineData("gci -Fo x")]
    [InlineData("dir -fi x")]
    [InlineData("gci -r -Recurse x")]
    [InlineData("gci -FollowSymlink x")]
    [InlineData("gc -r x")]
    [InlineData("cat -LP a -Path b")]
    [InlineData("gc -Wait x")]
    [InlineData("rm -Exclude x a")]
    [InlineData("mv -D x y")]
    [InlineData("ni -Type SymbolicLink x")]
    [InlineData("ConvertFrom-Json a.json")]
    [InlineData("gci -depth -1")]
    [InlineData("gci -ad -af")]
    [InlineData("gc -Last 1 -First 2 x")]
    [InlineData("cat -Raw -Head 2 x")]
    [InlineData("gc -Last ($n) x")]
    [InlineData("gc -First 1 -Head 2 x")]
    [InlineData("md -Type File x")]
    [InlineData(@"end { Get-Content .\a.txt } clean { $x = 1 }")]
    [InlineData(@"dynamicparam { $x = 1 } end { Get-Content .\a.txt }")]
    [InlineData(@"end { Get-Content .\a.txt }")]
    [InlineData(@"using module .\NeverLoad.psm1
Get-Content .\x")]
    [InlineData("# housing\nUsInG module .\\NeverLoad.psm1\ncat file.txt")]
    [InlineData(@"Get-Content .\file.txt &")]
    [InlineData(@"Get-Content .\file.txt | ConvertFrom-Json > out")]
    [InlineData(@"New-Item -LiteralPath .\foo")]
    [InlineData(@"Move-Item .\x .\*")]
    [InlineData(@"Get-Content .\x | ConvertFrom-Json | Where-Object Foo")]
    [InlineData(@"Get-Content -Path @('a')")]
    [InlineData(@"(Get-Content .\x | ConvertFrom-Json).foo()")]
    [InlineData(@"Get-Content .\a -Raw -Raw")]
    [InlineData(@"Get-Content $(Get-Location)")]
    [InlineData(@"Get-Content .\file.txt > .\out")]
    [InlineData(@"Get-Content .\file.txt | Some-Command")]
    [InlineData(@"Get-Content .\a -Encoding ascii")]
    [InlineData(@"Get-Content .\a; Remove-Item .\b")]
    [InlineData(@"& 'Get-Content' .\a")]
    [InlineData(@"Get-Content '.\incomplete")]
    [InlineData(@"Set-Content .\a.txt -Value $x")]
    [InlineData(@"Remove-Item .\* -Exclude x")]
    public void DeclinesUnsupportedInput(string input) => Assert.Null(Plan.Parse(input, input.Length));
}
