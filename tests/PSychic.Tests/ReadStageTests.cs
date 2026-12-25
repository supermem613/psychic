namespace PSychic.Tests;

public sealed class ReadStageTests
{
    [Fact]
    public void SelectProjectsPaginatesAndKeepsUniqueRows()
    {
        var input = Table(
            ["Name", "Length"],
            Row(("Name", "beta"), ("Length", 2)),
            Row(("Name", "alpha"), ("Length", 10)),
            Row(("Name", "beta"), ("Length", 2)),
            Row(("Name", "gamma"), ("Length", 30)));

        var result = ReadStages.Apply(input, Step("select",
            ("property", ["Name", "Length"]),
            ("skip", ["1"]),
            ("first", ["2"]),
            ("unique", [])), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(["Name", "Length"], result.Columns);
        Assert.Collection(result.Rows,
            row => Assert.Equal(("alpha", "10"), (row.Text("Name"), row.Text("Length"))),
            row => Assert.Equal(("beta", "2"), (row.Text("Name"), row.Text("Length"))));
        Assert.True(result.Partial);
        Assert.Equal("kept", result.Hint);
    }

    [Fact]
    public void SortIsStableNumericAndDescendingUnique()
    {
        var input = Table(["Name", "Rank"],
            Row(("Name", "first"), ("Rank", 2)),
            Row(("Name", "second"), ("Rank", 10)),
            Row(("Name", "third"), ("Rank", 2)),
            Row(("Name", "fourth"), ("Rank", "2")));

        var result = ReadStages.Apply(input, Step("sort",
            ("property", ["Rank"]),
            ("descending", []),
            ("unique", [])), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(["second", "first"], result.Rows.Select(row => row.Text("Name")).ToArray());
    }

    [Fact]
    public void DateSortUsesTimestampsNotFormattedStrings()
    {
        var input = Table(["When"], Row(("When", new DateTime(2024, 12, 31))), Row(("When", new DateTime(2025, 1, 1))));
        var result = ReadStages.Apply(input, Step("sort", ("property", ["When"]), ("descending", [])), default);
        Assert.NotNull(result);
        Assert.Equal(new DateTime(2025, 1, 1), result.Rows[0]["When"]);
    }

    [Fact]
    public void WhereSupportsTypedAndSimpleWildcardComparisons()
    {
        var input = Table(["Name", "Length"],
            Row(("Name", "alpha.txt"), ("Length", 10)),
            Row(("Name", "beta.log"), ("Length", 3)),
            Row(("Name", "gamma.txt"), ("Length", 20)));

        var numeric = ReadStages.Apply(input, Step("where",
            ("property", ["Length"]), ("ge", ["10"])), CancellationToken.None);
        Assert.NotNull(numeric);
        Assert.Equal(["alpha.txt", "gamma.txt"], numeric.Rows.Select(row => row.Text("Name")).ToArray());

        var wildcard = ReadStages.Apply(input, Step("where",
            ("property", ["Name"]), ("like", ["*.txt"])), CancellationToken.None);
        Assert.NotNull(wildcard);
        Assert.Equal(["alpha.txt", "gamma.txt"], wildcard.Rows.Select(row => row.Text("Name")).ToArray());

        Assert.Null(ReadStages.Apply(input, Step("where",
            ("property", ["Name"]), ("eq", ["a"]), ("ne", ["b"])), CancellationToken.None));
    }

    [Fact]
    public void GroupAndMeasureProduceTypedAggregates()
    {
        var input = Table(["Name", "Kind", "Length"],
            Row(("Name", "a"), ("Kind", "file"), ("Length", 2)),
            Row(("Name", "b"), ("Kind", "file"), ("Length", 5)),
            Row(("Name", "c"), ("Kind", "directory"), ("Length", null)));

        var group = ReadStages.Apply(input, Step("group",
            ("property", ["Kind"]), ("noelement", [])), CancellationToken.None);
        Assert.NotNull(group);
        Assert.Equal(["Count", "Name"], group.Columns);
        Assert.Equal(("2", "file"), (group.Rows[0].Text("Count"), group.Rows[0].Text("Name")));
        Assert.Equal(("1", "directory"), (group.Rows[1].Text("Count"), group.Rows[1].Text("Name")));

        var measure = ReadStages.Apply(input, Step("measure",
            ("property", ["Length"]),
            ("sum", []), ("average", []), ("minimum", []), ("maximum", [])), CancellationToken.None);
        Assert.NotNull(measure);
        Assert.Equal(["Count", "Sum", "Average", "Minimum", "Maximum"], measure.Columns);
        Assert.Equal(("2", "7", "3.5", "2", "5"),
            (measure.Rows[0].Text("Count"), measure.Rows[0].Text("Sum"), measure.Rows[0].Text("Average"),
             measure.Rows[0].Text("Minimum"), measure.Rows[0].Text("Maximum")));

        Assert.Equal("3", ReadStages.Apply(input, Step("measure"), CancellationToken.None)?.Rows[0].Text("Count"));
    }

    [Fact]
    public void MemberIsPrefixFilteredAndNeverReflectsExternalObjects()
    {
        var input = Table(["Name", "Length", "External"],
            Row(("Name", "item"), ("Length", 12), ("External", new Uri("https://example.invalid"))));

        var result = ReadStages.Apply(input, Step("member", ("name", ["Len"])), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Single(result.Rows);
        Assert.Equal("Length", result.Rows[0].Text("Name"));
        Assert.Equal("Property", result.Rows[0].Text("MemberType"));
        Assert.Equal("System.Int32", result.Rows[0].Text("TypeName"));
    }

    [Fact]
    public void SearchReturnsTypedLineAndLineNumberRows()
    {
        var input = Table(["Line"],
            Row(("Line", "first error")),
            Row(("Line", "second")),
            Row(("Line", "third ERROR")));

        var regex = ReadStages.Apply(input, Step("search",
            ("pattern", ["^.*error$"]), ("casesensitive", [])), CancellationToken.None);
        Assert.NotNull(regex);
        Assert.Equal(["first error"], regex.Rows.Select(row => row.Text("Line")).ToArray());
        Assert.Equal("1", regex.Rows[0].Text("LineNumber"));

        var simple = ReadStages.Apply(input, Step("search",
            ("pattern", ["error"]), ("simplematch", [])), CancellationToken.None);
        Assert.NotNull(simple);
        Assert.Equal(["first error", "third ERROR"], simple.Rows.Select(row => row.Text("Line")).ToArray());
    }

    [Fact]
    public void CountTextPropertiesAndDeclineUnknownFields()
    {
        var input = Table(["Name"], Row(("Name", "a")), Row(("Name", "b")));
        Assert.Equal("2", ReadStages.Apply(input, Step("measure", ("property", ["Name"])), default)?.Rows[0].Text("Count"));
        Assert.Null(ReadStages.Apply(input, Step("sort", ("property", ["Bogus"])), default));
        Assert.Null(ReadStages.Apply(input, Step("select", ("property", ["Bogus"])), default));
    }

    [Fact]
    public void UnsupportedStepsAndUppercaseKeysReturnNullWithoutMutation()
    {
        var input = Table(["Name"], Row(("Name", "alpha")));
        var copy = input.Rows[0]["Name"];

        Assert.Null(ReadStages.Apply(input, Step("unknown"), CancellationToken.None));
        Assert.Null(ReadStages.Apply(input, new ReadStep("select",
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["Property"] = ["Name"]
            }), CancellationToken.None));
        Assert.Equal(copy, input.Rows[0]["Name"]);
    }

    [Fact]
    public void CancellationIsHonored()
    {
        var input = Table(["Name"], Row(("Name", "alpha")));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            ReadStages.Apply(input, Step("select", ("property", ["Name"])), canceled.Token));
    }

    private static ReadTable Table(string[] columns, params ReadRow[] rows) =>
        new(columns, rows, true, "kept");

    private static ReadRow Row(params (string Name, object? Value)[] values)
    {
        var row = new ReadRow();
        foreach (var (name, value) in values) row[name] = value;
        return row;
    }

    private static ReadStep Step(string op, params (string Name, string[] Values)[] arguments)
    {
        var values = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (name, list) in arguments) values.Add(name, list);
        return new ReadStep(op, values);
    }
}
