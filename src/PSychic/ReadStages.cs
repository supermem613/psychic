using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace PSychic;

internal static class ReadStages
{
    private static readonly string[] ComparisonNames =
        ["eq", "ne", "like", "notlike", "gt", "ge", "lt", "le"];

    internal static ReadTable? Apply(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (input == null || step == null || step.Arguments == null) return null;
        token.ThrowIfCancellationRequested();

        if (!ValidKeys(step.Arguments)) return null;
        if (step.Op is "sort" or "select" or "measure" or "group" or "where" &&
            step.Values("property").Any(name => !input.Columns.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                !input.Rows.Any(row => row.ContainsKey(name)))) return null;

        return step.Op switch
        {
            "select" => Select(input, step, token),
            "sort" => Sort(input, step, token),
            "where" => Where(input, step, token),
            "group" => Group(input, step, token),
            "measure" => Measure(input, step, token),
            "member" => Member(input, step, token),
            "search" => Search(input, step, token),
            _ => null
        };
    }

    private static bool ValidKeys(Dictionary<string, string[]> arguments)
    {
        foreach (var key in arguments.Keys)
            if (key != key.ToLowerInvariant()) return false;
        return true;
    }

    private static bool HasOnly(Dictionary<string, string[]> arguments, params string[] names)
    {
        foreach (var key in arguments.Keys)
            if (Array.IndexOf(names, key) < 0) return false;
        return true;
    }

    private static bool Switch(Dictionary<string, string[]> arguments, string name)
    {
        return arguments.TryGetValue(name, out var values) && values.Length == 0;
    }

    private static bool SingleValue(Dictionary<string, string[]> arguments, string name, out string value)
    {
        value = "";
        if (!arguments.TryGetValue(name, out var values) || values is not [var single] ||
            string.IsNullOrWhiteSpace(single))
            return false;
        value = single;
        return true;
    }

    private static bool PropertyList(Dictionary<string, string[]> arguments, out string[] properties)
    {
        properties = [];
        if (!arguments.TryGetValue("property", out var values) || values.Length == 0) return false;
        var copy = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(values[i]) || Array.IndexOf(copy, values[i], 0, i) >= 0)
                return false;
            copy[i] = values[i];
        }
        properties = copy;
        return true;
    }

    private static bool NumberArgument(Dictionary<string, string[]> arguments, string name, out int number)
    {
        number = 0;
        if (!arguments.TryGetValue(name, out var values)) return true;
        return values is [var text] &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
            number >= 0;
    }

    private static bool IsScalar(object? value)
    {
        if (value == null) return true;
        return value switch
        {
            string or char or bool or byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal or DateTime or DateTimeOffset or TimeSpan or Guid => true,
            Enum => true,
            _ => false
        };
    }

    private static object? CopiedScalar(ReadRow row, string name)
    {
        if (!row.TryGetValue(name, out var value) || !IsScalar(value)) return null;
        return value;
    }

    private static string? ScalarText(object? value)
    {
        if (!IsScalar(value) || value == null) return null;
        return value switch
        {
            string text => text,
            char ch => ch.ToString(),
            bool b => b ? "True" : "False",
            IFormattable form => form.ToString(null, CultureInfo.InvariantCulture),
            _ => null
        };
    }

    private static bool TryNumeric(object? value, out decimal decimalValue, out double doubleValue)
    {
        decimalValue = 0;
        doubleValue = 0;
        switch (value)
        {
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                decimalValue = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                return true;
            case decimal decimalNumber:
                decimalValue = decimalNumber;
                return true;
            case float floatNumber:
                if (float.IsFinite(floatNumber))
                {
                    doubleValue = floatNumber;
                    return true;
                }
                return false;
            case double doubleNumber:
                if (double.IsFinite(doubleNumber))
                {
                    doubleValue = doubleNumber;
                    return true;
                }
                return false;
            case string text:
                if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed))
                {
                    decimalValue = parsed;
                    return true;
                }
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedDouble) &&
                    double.IsFinite(parsedDouble))
                {
                    doubleValue = parsedDouble;
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static int CompareNumericOrText(object? left, object? right)
    {
        if (left is DateTime date && right is DateTime otherDate) return date.CompareTo(otherDate);
        if (left is TimeSpan time && right is TimeSpan otherTime) return time.CompareTo(otherTime);
        if (TryNumeric(left, out var leftDecimal, out var leftDouble) &&
            TryNumeric(right, out var rightDecimal, out var rightDouble))
        {
            if (leftDouble == 0 && rightDouble == 0)
                return leftDecimal.CompareTo(rightDecimal);
            if (leftDouble != 0 || rightDouble != 0)
            {
                if (!TryDouble(left, out var ld) || !TryDouble(right, out var rd)) return 0;
                return ld.CompareTo(rd);
            }
        }
        var lt = ScalarText(left);
        var rt = ScalarText(right);
        if (lt == null && rt == null) return 0;
        if (lt == null) return 1;
        if (rt == null) return -1;
        return string.Compare(lt, rt, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryDouble(object? value, out double number)
    {
        if (TryNumeric(value, out var decimalValue, out var doubleValue))
        {
            if (doubleValue != 0) number = doubleValue;
            else number = (double)decimalValue;
            return true;
        }
        number = 0;
        return false;
    }

    private static string KeyFor(object? value)
    {
        if (!IsScalar(value) || value == null) return "N:";
        if (TryNumeric(value, out var decimalValue, out var doubleValue))
            return doubleValue != 0
                ? "D:" + doubleValue.ToString("R", CultureInfo.InvariantCulture)
                : "V:" + decimalValue.ToString(CultureInfo.InvariantCulture);
        return "S:" + (ScalarText(value) ?? "").ToUpperInvariant();
    }

    private static string RowKey(IReadOnlyList<string> properties, ReadRow row)
    {
        var parts = new string[properties.Count];
        for (int i = 0; i < properties.Count; i++)
            parts[i] = KeyFor(CopiedScalar(row, properties[i]));
        return string.Join('\u001f', parts);
    }

    private static ReadTable? Select(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "property", "first", "last", "skip", "unique") ||
            !NumberArgument(step.Arguments, "first", out var first) ||
            !NumberArgument(step.Arguments, "last", out var last) ||
            !NumberArgument(step.Arguments, "skip", out var skip) ||
            step.Has("first") && step.Has("last")) return null;

        var properties = input.Columns;
        if (step.Has("property") && !PropertyList(step.Arguments, out properties)) return null;
        IEnumerable<ReadRow> page = step.Has("last")
            ? input.Rows.SkipLast(skip).TakeLast(last)
            : input.Rows.Skip(skip);
        if (step.Has("first")) page = page.Take(first);
        if (step.Has("unique")) page = page.DistinctBy(row => RowKey(properties, row));

        var projected = new List<ReadRow>();
        foreach (var source in page)
        {
            token.ThrowIfCancellationRequested();
            if (!step.Has("property"))
            {
                projected.Add(source);
                continue;
            }
            var row = new ReadRow();
            foreach (var property in properties)
                row[property] = CopiedScalar(source, property);
            projected.Add(row);
        }
        return input with { Columns = properties, Rows = projected, SourceType = step.Has("property") ? null : input.SourceType };
    }

    private sealed class SortComparer(bool descending) : IComparer<object?>
    {
        public int Compare(object? left, object? right)
        {
            if (!IsScalar(left) || left == null) return IsScalar(right) && right != null ? 1 : 0;
            if (!IsScalar(right) || right == null) return -1;
            int result = CompareNumericOrText(left, right);
            return descending ? -result : result;
        }
    }

    private static ReadTable? Sort(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "property", "descending", "unique") ||
            !PropertyList(step.Arguments, out var properties)) return null;
        bool descending = step.Arguments.ContainsKey("descending");
        bool unique = step.Arguments.ContainsKey("unique");
        if (descending && !Switch(step.Arguments, "descending") ||
            unique && !Switch(step.Arguments, "unique")) return null;

        var comparer = new SortComparer(descending);
        IOrderedEnumerable<ReadRow>? sorted = null;
        foreach (var property in properties)
        {
            object? Key(ReadRow row)
            {
                token.ThrowIfCancellationRequested();
                return CopiedScalar(row, property);
            }
            sorted = sorted == null ? input.Rows.OrderBy(Key, comparer) : sorted.ThenBy(Key, comparer);
        }
        var result = unique ? sorted!.DistinctBy(row => RowKey(properties, row)) : sorted!;
        return input with { Rows = result.ToList() };
    }

    private static ReadTable? Where(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "property", "eq", "ne", "like", "notlike", "gt", "ge", "lt", "le") ||
            !SingleValue(step.Arguments, "property", out var property)) return null;

        string? comparison = null;
        string? operand = null;
        foreach (var name in ComparisonNames)
        {
            if (!step.Arguments.ContainsKey(name)) continue;
            if (comparison != null || !step.Arguments.TryGetValue(name, out var values) ||
                values is not [var value]) return null;
            comparison = name;
            operand = value;
        }
        if (comparison == null || operand == null ||
            comparison is "like" or "notlike" && operand.IndexOfAny(['[', ']']) >= 0) return null;

        var rows = new List<ReadRow>();
        foreach (var row in input.Rows)
        {
            token.ThrowIfCancellationRequested();
            var value = CopiedScalar(row, property);
            if (Matches(value, comparison, operand) is not { } matches) return null;
            if (matches) rows.Add(row);
        }
        return input with { Rows = rows };
    }

    private static bool? Matches(object? value, string comparison, string operand)
    {
        if (comparison is "like" or "notlike")
        {
            var text = ScalarText(value);
            if (text == null) return comparison == "notlike";
            bool matched = FileSystemName.MatchesSimpleExpression(operand, text);
            return comparison == "like" ? matched : !matched;
        }

        int compare;
        if (value is not string && TryNumeric(value, out _, out _))
        {
            if (!TryNumeric(operand, out _, out _)) return null;
            compare = CompareNumericOrText(value, operand);
        }
        else if (value is DateTime date)
        {
            if (!DateTime.TryParse(operand, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return null;
            compare = date.CompareTo(parsed);
        }
        else if (value is bool b)
        {
            if (!bool.TryParse(operand, out var bo)) return null;
            compare = b.CompareTo(bo);
        }
        else
        {
            var lt = ScalarText(value);
            if (lt == null) return comparison == "ne";
            compare = string.Compare(lt, operand, StringComparison.OrdinalIgnoreCase);
        }

        return comparison switch
        {
            "eq" => compare == 0,
            "ne" => compare != 0,
            "gt" => compare > 0,
            "ge" => compare >= 0,
            "lt" => compare < 0,
            "le" => compare <= 0,
            _ => false
        };
    }

    private static ReadTable? Group(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "property", "noelement") ||
            !SingleValue(step.Arguments, "property", out var property)) return null;
        if (step.Arguments.ContainsKey("noelement") && !Switch(step.Arguments, "noelement")) return null;

        var groups = new Dictionary<string, ReadRow>();
        foreach (var row in input.Rows)
        {
            token.ThrowIfCancellationRequested();
            var value = CopiedScalar(row, property);
            string key = KeyFor(value);
            if (!groups.TryGetValue(key, out var group))
                groups[key] = group = new() { ["Count"] = 0, ["Name"] = value };
            group["Count"] = (int)group["Count"]! + 1;
        }
        return new(["Count", "Name"], groups.Values.ToList(), input.Partial, input.Hint);
    }

    private static ReadTable? Measure(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "property", "sum", "average", "minimum", "maximum")) return null;
        var property = step.Get("property");
        bool numeric = step.Has("sum") || step.Has("average") || step.Has("minimum") || step.Has("maximum");
        if (numeric && property == null && input.Columns.Length != 1) return null;

        int count = 0;
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var row in input.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (property != null && CopiedScalar(row, property) == null) continue;
            if (numeric)
            {
                if (!TryDouble(CopiedScalar(row, property ?? input.Columns[0]), out var number)) return null;
                sum += number;
                min = Math.Min(min, number);
                max = Math.Max(max, number);
            }
            count++;
        }
        var result = new ReadRow { ["Count"] = count };
        if (step.Has("sum")) result["Sum"] = sum;
        if (step.Has("average")) result["Average"] = count > 0 ? sum / count : null;
        if (step.Has("minimum")) result["Minimum"] = count > 0 ? min : null;
        if (step.Has("maximum")) result["Maximum"] = count > 0 ? max : null;
        return new(result.Keys.ToArray(), [result], input.Partial, input.Hint);
    }

    private static ReadTable? Member(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "name")) return null;
        string? prefix = null;
        if (step.Arguments.ContainsKey("name"))
        {
            if (!SingleValue(step.Arguments, "name", out var value)) return null;
            prefix = value;
        }

        var names = new List<string>();
        foreach (var column in input.Columns)
        {
            token.ThrowIfCancellationRequested();
            if (!names.Contains(column, StringComparer.OrdinalIgnoreCase)) names.Add(column);
        }
        foreach (var row in input.Rows)
        {
            token.ThrowIfCancellationRequested();
            foreach (var name in row.Keys)
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        }

        var rows = new List<ReadRow>();
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            if (!ReadStep.Matches(name, prefix)) continue;

            object? first = null;
            bool found = false;
            foreach (var row in input.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (!row.TryGetValue(name, out var value)) continue;
                if (!IsScalar(value)) { found = false; break; }
                if (value != null)
                {
                    first = value;
                    found = true;
                    break;
                }
                found = true;
            }
            if (!found) continue;

            string typeName = TypeName(first);
            rows.Add(new ReadRow
            {
                ["Name"] = name,
                ["MemberType"] = "Property",
                ["TypeName"] = typeName,
                ["Definition"] = $"{typeName} {name}"
            });
        }
        // Only provider-owned framework types, never a runspace object's runtime type.
        if (input.Rows.Count > 0 && input.SourceType is { } type)
        {
            var methods = type.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)
                .Where(m => !m.IsSpecialName && ReadStep.Matches(m.Name, prefix)).DistinctBy(m => m.Name);
            foreach (var method in methods)
                rows.Add(new() { ["Name"] = method.Name, ["MemberType"] = "Method", ["TypeName"] = type.FullName,
                    ["Definition"] = method.ToString() });
        }
        return new ReadTable(["Name", "MemberType", "TypeName", "Definition"], rows,
            input.Partial, input.Hint);
    }

    private static string TypeName(object? value) => value?.GetType().FullName ?? "System.Object";

    private static ReadTable? Search(ReadTable input, ReadStep step, CancellationToken token)
    {
        if (!HasOnly(step.Arguments, "pattern", "simplematch", "casesensitive") ||
            !SingleValue(step.Arguments, "pattern", out var pattern)) return null;
        if (step.Arguments.ContainsKey("simplematch") && !Switch(step.Arguments, "simplematch")) return null;
        if (step.Arguments.ContainsKey("casesensitive") && !Switch(step.Arguments, "casesensitive")) return null;

        bool simple = step.Arguments.ContainsKey("simplematch");
        bool caseSensitive = step.Arguments.ContainsKey("casesensitive");
        Regex? regex = null;
        if (!simple)
        {
            try
            {
                var options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
                if (!caseSensitive) options |= RegexOptions.IgnoreCase;
                regex = new Regex(pattern, options);
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        var rows = new List<ReadRow>();
        for (int i = 0; i < input.Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = input.Rows[i];
            string? line = null;
            if (source.TryGetValue("Line", out var lineValue))
                line = ScalarText(lineValue);
            else if (source.TryGetValue("Value", out var value))
                line = ScalarText(value);
            else if (input.Columns.Length == 1)
                line = ScalarText(CopiedScalar(source, input.Columns[0]));

            if (line == null) continue;
            bool matches = simple
                ? line.Contains(pattern, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                : regex!.IsMatch(line);
            if (!matches) continue;

            int lineNumber = i + 1;
            if (source.TryGetValue("LineNumber", out var number))
            {
                if (TryLineNumber(number, out var existing)) lineNumber = existing;
            }
            rows.Add(new ReadRow
            {
                ["Line"] = line,
                ["LineNumber"] = lineNumber
            });
        }
        return new ReadTable(["Line", "LineNumber"], rows, input.Partial, input.Hint);
    }

    private static bool TryLineNumber(object? value, out int number)
    {
        number = 0;
        if (value is int integer && integer > 0)
        {
            number = integer;
            return true;
        }
        return value is string text &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
            number > 0;
    }
}
