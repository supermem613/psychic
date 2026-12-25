using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PSychic.Tests;

public sealed class PromptTests
{
    [Theory]
    [InlineData(18, "a", false, false, " 1 \u2502 a  (+6 more)")]
    [InlineData(17, "a", false, false, " 1 \u2502 a  (+6 more)")]
    [InlineData(16, "a", false, false, " 1 \u2502 a...")]
    [InlineData(12, "a", true, false, "a  (+6 more)")]
    [InlineData(17, "a", false, true, " 1 \u2502 a  (...)")]
    [InlineData(13, "a", false, true, " 1 \u2502 a  (...)")]
    [InlineData(12, "a", false, true, "(...)")]
    [InlineData(16, "abcdefghijk", false, false, " 1 \u2502 abcdefgh...")]
    [InlineData(20, "abcdefghijk", false, false, " 1 \u2502 a...  (+6 more)")]
    public void NarrowSingleRowKeepsOmittedCountWhenItFits(int width, string text, bool listing, bool partial, string expected)
    {
        var panel = PanelContent.Decode($"""[7,["{text}"]]""", 1, partial, listing ? RowKind.Listing : RowKind.Content);
        var original = new System.Management.Automation.Host.BufferCell[1, width];
        for (int x = 0; x < original.Length; x++)
            original[0, x] = new(' ', ConsoleColor.Gray, ConsoleColor.Black,
                System.Management.Automation.Host.BufferCellType.Complete);
        var rendered = panel!.Paint(original);
        Assert.NotNull(rendered);
        Assert.Equal(expected, new string(Enumerable.Range(0, rendered.Length)
            .Select(x => rendered[0, x].Character).ToArray()).TrimEnd());
    }

    [Theory]
    [InlineData(1, false, 0, 8)]
    [InlineData(1, true, 0, 8)]
    [InlineData(2, false, 1, 5)]
    [InlineData(2, true, 1, 5)]
    public void GeneratedOmissionsAreYellowButLiteralDotsStayGray(int height, bool partial, int row, int column)
    {
        var panel = PanelContent.Decode(height == 1 ? """[3,["a"]]""" : """[3,["a","b"]]""", height, partial);
        var cells = panel!.Paint(new System.Management.Automation.Host.BufferCell[height, 26], true)!;
        Assert.Equal(ConsoleColor.Yellow, cells[row, column].ForegroundColor);
        Assert.Equal(ConsoleColor.Gray, cells[0, 5].ForegroundColor);
        var text = PanelContent.Decode("""[1,["a...more text"]]""", 1, false)!;
        var narrow = text.Paint(new System.Management.Automation.Host.BufferCell[1, 12], true)!;
        Assert.Equal(ConsoleColor.Gray, narrow[0, 8].ForegroundColor);
        Assert.Equal(ConsoleColor.Yellow, narrow[0, 9].ForegroundColor);
    }

    [Theory]
    [InlineData(false, "     (...)")]
    [InlineData(true, "(...)")]
    public void IncompletePreviewUsesEllipsisInsteadOfAnUncertainCount(bool listing, string expected)
    {
        var panel = PanelContent.Decode("""[2,["first","second"]]""", 2, true, listing ? RowKind.Listing : RowKind.Content);
        var blank = new System.Management.Automation.Host.BufferCell[2, 20];
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 20; x++)
                blank[y, x] = new(' ', ConsoleColor.Gray, ConsoleColor.Black,
                    System.Management.Automation.Host.BufferCellType.Complete);
        var rendered = panel!.Paint(blank)!;
        Assert.Equal(expected, new string(Enumerable.Range(0, 20).Select(x => rendered[1, x].Character).ToArray()).TrimEnd());
    }

    [Theory]
    [InlineData(7, -1, 6)]
    [InlineData(12, 5, 4)]
    [InlineData(2, -1, 1)]
    [InlineData(8, -1, 7)]
    public void ExpandedPanelUsesOnlyFreeRowsAndPreservesRepaints(int height, int occupied, int expected)
    {
        using var fixture = new PanelFixture();
        File.WriteAllText(Path.Join(fixture.Root, "notes.txt"),
            "MIT License\r\n\r\n  indented\r\nfourth\u001b[31m\r\nfifth\r\nsixth\r\nseventh\r\n");
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        session.AddScript("""
            using namespace System.Management.Automation.Host
            param($path, $root, $height, $occupied)
            $ErrorActionPreference = 'Stop'
            $probe = Import-Module $path -PassThru
            & $probe {
                param($root, $height, $occupied)
                $screen = [pscustomobject]@{
                    Root = $root; WindowSize = [Size]::new(48, $height)
                    WindowPosition = [Coordinates]::new(0, 0); CursorPosition = [Coordinates]::new(20, 0)
                    Grid = [BufferCell[,]]::new($height, 48)
                }
                for ($y = 0; $y -lt $height; $y++) {
                    for ($x = 0; $x -lt 48; $x++) {
                        $screen.Grid[$y,$x] = [BufferCell]::new(' ', 'Gray', 'Black', 'Complete')
                    }
                }
                if ($occupied -gt 0) { $screen.Grid[$occupied,0] = [BufferCell]::new('H','Yellow','Black','Complete') }
                $screen | Add-Member ScriptMethod GetBufferContents {
                    param($rect)
                    $rows = $rect.Bottom - $rect.Top + 1
                    $cols = $rect.Right - $rect.Left + 1
                    $data = [BufferCell[,]]::new($rows, $cols)
                    for ($y=0; $y -lt $rows; $y++) {
                        for ($x=0; $x -lt $cols; $x++) {
                            $data[$y,$x] = $this.Grid[($rect.Top+$y),($rect.Left+$x)]
                        }
                    }
                    return ,$data
                }
                $screen | Add-Member ScriptMethod SetBufferContents {
                    param($origin, $cells)
                    for ($y=0; $y -lt $cells.GetLength(0); $y++) {
                        for ($x=0; $x -lt $cells.GetLength(1); $x++) {
                            $this.Grid[($origin.Y+$y),($origin.X+$x)] = $cells[$y,$x]
                        }
                    }
                }
                $view = Start-PSychicPreview $screen { param($s) 'Get-Content notes.txt', 21, $s.Root }
                try {
                    $clock = [Diagnostics.Stopwatch]::StartNew()
                    while ($screen.Grid[1,1].Character -eq ' ' -and $clock.ElapsedMilliseconds -lt 3000) {
                        [void][Threading.Thread]::Yield()
                    }
                    for ($y=1; $y -lt $height; $y++) {
                        $line = (-join (0..47 | ForEach-Object { $screen.Grid[$y,$_].Character })).TrimEnd()
                        if ($line -and $line -ne 'H') { $line }
                    }
                    if ($height -gt 2) {
                        "ink:$($screen.Grid[1,1].ForegroundColor),$($screen.Grid[1,3].ForegroundColor),$($screen.Grid[1,5].ForegroundColor)"
                        $screen.Grid[1,5] = [BufferCell]::new('M','Yellow','Black','Complete')
                    }
                } finally { Stop-PSychicPreview $view }
                "left:" + (-join ($screen.Grid | ForEach-Object Character)).Replace(' ', '')
            } $root $height $occupied
            """).AddArgument(Path.Join(AppContext.BaseDirectory, "PSychic.psd1")).AddArgument(fixture.Root)
            .AddArgument(height).AddArgument(occupied);
        var lines = session.Invoke<string>();
        Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
        if (expected == 1)
        {
            Assert.Equal([" 1 \u2502 MIT License  (+6 more)", "left:"], lines);
            return;
        }
        string[] panel = [" 1 \u2502 MIT License", " 2 \u2502", " 3 \u2502   indented", " 4 \u2502 fourth", " 5 \u2502 fifth",
            " 6 \u2502 sixth", " 7 \u2502 seventh"];
        if (expected < panel.Length) panel[expected - 1] = $"     +{panel.Length - expected + 1} more lines";
        Assert.Equal(panel.Take(expected), lines.Take(expected));
        Assert.Equal("ink:DarkCyan,DarkCyan,Gray", lines[expected]);
        Assert.Equal(occupied > 0 ? "left:MH" : "left:M", lines[expected + 1]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void BottomRowOverlaysOutputAndRestoresItAfterAScroll(bool repeated, bool repaint)
    {
        using var fixture = new PanelFixture();
        File.WriteAllText(Path.Join(fixture.Root, "notes.txt"), "first\nsecond");
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        session.AddScript("""
            using namespace System.Management.Automation.Host
            param($path, $root, $repeated, $repaint)
            $ErrorActionPreference = 'Stop'
            $probe = Import-Module $path -PassThru
            & $probe {
                param($root, $repeated, $repaint)
                $screen = [pscustomobject]@{
                    Root = $root; WindowSize = [Size]::new(24, 6)
                    WindowPosition = [Coordinates]::new(0, 2); CursorPosition = [Coordinates]::new(3, 7)
                    Grid = [BufferCell[,]]::new(8, 24); Line = 'gc notes.txt'
                }
                $old = @('top','before','visible','older','output','previous output','another old line','PS>gc notes.txt')
                for ($y=0; $y -lt 8; $y++) {
                    for ($x=0; $x -lt 24; $x++) {
                        $screen.Grid[$y,$x] = [BufferCell]::new($old[$y].PadRight(24)[$x], 'Yellow','Black','Complete')
                    }
                }
                $screen | Add-Member ScriptMethod GetBufferContents {
                    param($rect)
                    $rows = $rect.Bottom - $rect.Top + 1
                    $cells = [BufferCell[,]]::new($rows,24)
                    for ($y=0; $y -lt $rows; $y++) {
                        for ($x=0; $x -lt 24; $x++) { $cells[$y,$x] = $this.Grid[($rect.Top+$y),$x] }
                    }
                    return ,$cells
                }
                $screen | Add-Member ScriptMethod SetBufferContents {
                    param($origin, $cells)
                    for ($y=0; $y -lt $cells.GetLength(0); $y++) {
                        for ($x=0; $x -lt 24; $x++) { $this.Grid[($origin.Y+$y),$x] = $cells[$y,$x] }
                    }
                }
                function Row($y) { (-join (0..23 | ForEach-Object { $screen.Grid[$y,$_].Character })).TrimEnd() }
                $view = Start-PSychicPreview $screen { param($s) $s.Line, $s.Line.Length, $s.Root }
                # This fixture drives updates explicitly, not via the idle timer.
                $view.Timer.Stop()
                $screen.CursorPosition = [Coordinates]::new(15,7)
                function Refresh {
                    $clock = [Diagnostics.Stopwatch]::StartNew()
                    do {
                        Update-PSychicLabel $view
                        if ($view.Label) { break }
                        [void][Threading.Thread]::Yield()
                    } while ($clock.ElapsedMilliseconds -lt 3000)
                }
                try {
                    Refresh
                    Row 5; Row 6; Row 7
                    $screen.Grid[5,5] = [BufferCell]::new('X','Magenta','Black','Complete')
                    $screen.Line = ''
                    Update-PSychicLabel $view
                    if ($view.Failure) { throw $view.Failure }
                    Row 5; Row 6
                    $screen.Line = 'gc notes.txt'
                    Refresh
                    $screen.CursorPosition = [Coordinates]::new(2,7)
                    Update-PSychicLabel $view
                    Row 6
                    if ($repeated) { $screen.Line = 'gc notes.txt -Head 1' }
                    $screen.CursorPosition = [Coordinates]::new(($screen.Line.Length+3),7)
                    Refresh
                    if ($repeated) {
                        for ($x=0; $x -lt 24; $x++) { $screen.Grid[5,$x] = $screen.Grid[6,$x] }
                        $screen.Grid[6,5] = [BufferCell]::new('M','Green','Black','Complete')
                        $screen.Line = ''
                        Update-PSychicLabel $view
                        Row 4; Row 5; Row 6
                        return
                    }
                    if ($repaint) {
                        for ($y=5; $y -le 6; $y++) {
                            for ($x=0; $x -lt 24; $x++) {
                                if ($screen.Grid[$y,$x].Character -ne ' ') {
                                    $screen.Grid[$y,$x] = [BufferCell]::new('R','Green','Black','Complete')
                                }
                            }
                        }
                    }
                    for ($y=2; $y -lt 7; $y++) {
                        for ($x=0; $x -lt 24; $x++) { $screen.Grid[$y,$x] = $screen.Grid[($y+1),$x] }
                    }
                    for ($x=0; $x -lt 24; $x++) { $screen.Grid[7,$x] = [BufferCell]::new(' ','Gray','Black','Complete') }
                    $screen.CursorPosition = [Coordinates]::new(0,7)
                } finally { Stop-PSychicPreview $view }
                if ($view.Failure) { throw $view.Failure }
                Row 4; Row 5; Row 6
                "colors:$($screen.Grid[4,5].ForegroundColor),$($screen.Grid[5,5].ForegroundColor)"
                "cursor:$($screen.CursorPosition.X),$($screen.CursorPosition.Y)"
            } $root $repeated $repaint
            """).AddArgument(Path.Join(AppContext.BaseDirectory, "PSychic.psd1")).AddArgument(fixture.Root)
            .AddArgument(repeated).AddArgument(repaint);
        var output = session.Invoke<string>();
        Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
        Assert.Equal([" 1 \u2502 first", " 2 \u2502 second", "PS>gc notes.txt", "previXus output", "another old line",
            "another old line"], output.Take(6));
        string[] restored = repeated ? ["output", " 1 \u2502 first", "anothMr old line"] :
            repaint ? ["pReRiRRRRRutput", "aRoRhRRRRRR line", "PS>gc notes.txt", "colors:Green,Green", "cursor:0,7"] :
            ["previXus output", "another old line", "PS>gc notes.txt", "colors:Magenta,Yellow", "cursor:0,7"];
        Assert.Equal(restored, output.Skip(6));
    }

    [Fact]
    public void ClosingThePanelAfterAResizePreservesTheInputResult()
    {
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        session.AddScript("""
            param($path)
            $ErrorActionPreference = 'Stop'
            $probe = Import-Module $path -PassThru
            & $probe {
                $screen = [pscustomobject]@{}
                $screen | Add-Member ScriptMethod GetBufferContents { throw 'Region no longer visible' }
                $view = Start-PSychicPreview $screen { '', 0, '' }
                $view.Label = 'keys: name'
                try { 'abc' } finally { Stop-PSychicPreview $view }
                $ExecutionContext.Events.Subscribers.Where({ $_.SourceIdentifier -like 'PSychic.*' }).Count
            }
            """).AddArgument(Path.Combine(AppContext.BaseDirectory, "PSychic.psd1"));
        var output = session.Invoke<string>();
        Assert.Equal(["abc", "0"], output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedPanelPreservesHostRepaints(bool repaint)
    {
        using var fixture = new PanelFixture();
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        session.AddScript("""
            using namespace System.Management.Automation.Host
            param($path, $repaint, $root)
            $ErrorActionPreference = 'Stop'
            $probe = Import-Module $path -PassThru
            & $probe {
                param($repaint, $root)
                $screen = [pscustomobject]@{
                    Color = 'Gray'
                    WindowSize = [Size]::new(80, 25)
                    WindowPosition = [Coordinates]::new(0, 0)
                    CursorPosition = [Coordinates]::new(12, 4)
                    Label = ''
                    Position = 6
                    Root = $root
                }
                $screen | Add-Member ScriptMethod GetBufferContents {
                    param($rect)
                    $n = $rect.Right - $rect.Left + 1
                    $cells = [BufferCell[,]]::new(1, $n)
                    for ($i = 0; $i -lt $n; $i++) {
                        $cells[0,$i] = [BufferCell]::new($this.Label.PadRight($n)[$i], $this.Color, 'Black', 'Complete')
                    }
                    return ,$cells
                }
                $screen | Add-Member ScriptMethod SetBufferContents {
                    param($origin, $cells)
                    $this.Label = (-join ($cells | ForEach-Object Character)).TrimEnd()
                    $this.Color = $cells[0,0].ForegroundColor
                }
                $view = Start-PSychicPreview $screen { param($s) 'code a.json b.json', $s.Position, $s.Root }
                try {
                    foreach ($p in 6, 14) {
                        $screen.Position = $p
                        $key = if ($p -eq 6) { 'first' } else { 'second' }
                        $clock = [Diagnostics.Stopwatch]::StartNew()
                        do {
                            $actual = $screen.Label
                            if ($actual -eq "object keys: $key") { break }
                            [void][Threading.Thread]::Yield()
                        } while ($clock.ElapsedMilliseconds -lt 3000)
                        $actual
                    }
                    if ($repaint) { $screen.Color = 'Magenta' }
                } finally {
                    Stop-PSychicPreview $view
                }
                "label:$($screen.Label)"
                "color:$($screen.Color)"
                "cursor:$($screen.CursorPosition.X),$($screen.CursorPosition.Y)"
            } $repaint $root
            """).AddArgument(Path.Combine(AppContext.BaseDirectory, "PSychic.psd1")).AddArgument(repaint).AddArgument(fixture.Root);
        var output = session.Invoke<string>();
        Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
        Assert.Equal(["object keys: first", "object keys: second",
            repaint ? "label:object keys: second" : "label:",
            repaint ? "color:Magenta" : "color:Gray", "cursor:12,4"], output);
    }

    [Fact]
    public void TemporaryPromptRestoresOriginalReader()
    {
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        session.AddScript("function global:PSConsoleHostReadLine { 'original reader' }").Invoke();
        session.Commands.Clear();
        session.AddScript("""
            param($path)
            $probe = Import-Module $path -PassThru -ErrorAction Stop
            try {
                (Get-Command PSConsoleHostReadLine).ResolvedCommand.Name
            } finally {
                Remove-Module $probe
            }
            PSConsoleHostReadLine
            """).AddArgument(Path.Combine(AppContext.BaseDirectory, "PSychic.psd1"));
        var output = session.Invoke<string>();
        Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
        Assert.Equal(["Read-PSychicLine", "original reader"], output);
    }

    private sealed class PanelFixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("PSychic-panel-").FullName;

        public PanelFixture()
        {
            File.WriteAllText(Path.Join(Root, "a.json"), """{"first":"hidden"}""");
            File.WriteAllText(Path.Join(Root, "b.json"), """{"second":"also hidden"}""");
        }

        public void Dispose() => Directory.Delete(Root, true);
    }
}
