namespace RetroSharp.Sdk;

using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Reads immutable byte tables and fixed byte projections of project-owned ASCII records.</summary>
public static class ProjectImmutableDataReader
{
    /// <summary>Produces logical tables in declaration order; paths are diagnostic identities only.</summary>
    public static IReadOnlyList<ProjectImmutableDataTable> Read(string name, string declaredPath, string source)
    {
        InvalidOperationException Error(string detail) => new($"Project immutable data '{declaredPath}' {detail}.");
        try
        {
            using var document = JsonDocument.Parse(source);
            var root = document.RootElement;
            RejectDuplicateProperties(root, "$", Error);
            if (!IsIdentifier(name)) throw Error($"name '{name}' is not a valid RetroSharp identifier");
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tables", out var definitions)
                || definitions.ValueKind != JsonValueKind.Array) throw Error("must contain a 'tables' array");
            var records = ReadRecords(root, Error);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var tables = new List<ProjectImmutableDataTable>();
            foreach (var definition in definitions.EnumerateArray())
            {
                var tableName = RequiredString(definition, "name", "each table", Error);
                if (!IsIdentifier(tableName)) throw Error($"table name '{tableName}' is not a valid RetroSharp identifier");
                if (!names.Add(tableName)) throw Error($"table '{tableName}' is declared more than once");
                var location = $"table '{tableName}'";
                var hasValues = definition.TryGetProperty("values", out var values);
                var hasSelect = definition.TryGetProperty("select", out var select);
                if (hasValues == hasSelect) throw Error($"{location} must declare exactly one of 'values' or 'select'");
                byte[] bytes;
                if (hasValues)
                {
                    if (values.ValueKind != JsonValueKind.Array) throw Error($"{location} must contain a 'values' array");
                    bytes = values.EnumerateArray().Select((value, index) =>
                    {
                        if (!value.TryGetByteValue(out var result)) throw Error($"{location} value {index} is outside byte range 0..255");
                        return result;
                    }).ToArray();
                }
                else
                {
                    if (records.Count == 0) throw Error($"{location} select requires non-empty 'records'");
                    bytes = Project(select, records, location, Error);
                }
                if (CompilerGeneratedRomTable.ProblemOf($"{name}_{tableName}", bytes.Length) is { } problem) throw Error($"{location}: {problem}");
                tables.Add(new ProjectImmutableDataTable($"{name}_{tableName}", declaredPath, bytes));
            }
            if (tables.Count == 0) throw Error("must declare at least one table");
            return tables;
        }
        catch (JsonException exception)
        {
            throw Error($"is not valid JSON: {exception.Message}");
        }
    }

    private static List<TextRecord> ReadRecords(JsonElement root, Func<string, InvalidOperationException> error)
    {
        var records = new List<TextRecord>();
        if (!root.TryGetProperty("records", out var elements)) return records;
        if (elements.ValueKind != JsonValueKind.Array || elements.GetArrayLength() is 0 or > 255)
            throw error("'records' must contain 1..255 records");
        var alphabet = RequiredString(root, "alphabet", "artifact with records", error);
        if (alphabet.Any(character => character > 127) || alphabet.Distinct().Count() != alphabet.Length)
            throw error("'alphabet' must contain distinct ASCII characters");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in elements.EnumerateArray())
        {
            var id = RequiredString(element, "id", "each record", error);
            if (!ids.Add(id)) throw error($"record '{id}' is declared more than once");
            var location = $"record '{id}'";
            if (!element.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array
                || rows.GetArrayLength() is 0 or > 255) throw error($"{location} must contain 1..255 rows");
            var strings = rows.EnumerateArray().Select((row, index) =>
            {
                if (row.ValueKind != JsonValueKind.String || row.GetString()!.Length is 0 or > 255)
                    throw error($"{location} row {index} must contain 1..255 ASCII characters");
                var text = row.GetString()!;
                for (var column = 0; column < text.Length; column++)
                    if (!alphabet.Contains(text[column])) throw error($"{location} row {index} column {column} contains a character outside 'alphabet'");
                return text;
            }).ToArray();
            if (strings.Any(row => row.Length != strings[0].Length)) throw error($"{location} rows must have equal lengths");
            records.Add(new TextRecord(id, strings, alphabet));
        }
        return records;
    }

    private static byte[] Project(JsonElement select, IReadOnlyList<TextRecord> records, string location,
        Func<string, InvalidOperationException> error)
    {
        var operation = RequiredString(select, "operation", location + " select", error);
        var symbols = RequiredString(select, "symbols", location + " select", error);
        if (symbols.Distinct().Count() != symbols.Length || symbols.Any(character => !records[0].Alphabet.Contains(character)))
            throw error($"{location} select symbols must be distinct members of 'alphabet'");
        string[] fields = operation switch
        {
            "bits" => ["operation", "symbols", "row", "offset"],
            "count" => ["operation", "symbols"],
            "x" or "y" => ["operation", "symbols", "occurrence", "default"],
            _ => throw error($"{location} select operation '{operation}' is unsupported"),
        };
        foreach (var property in select.EnumerateObject())
            if (!fields.Contains(property.Name)) throw error($"{location} select field '{property.Name}' is unsupported for '{operation}'");
        int ByteField(string field) => select.TryGetProperty(field, out var value) && value.TryGetByteValue(out var result)
            ? result : throw error($"{location} select '{field}' must be a byte value 0..255");
        var rowIndex = operation == "bits" ? ByteField("row") : 0;
        var offset = operation == "bits" ? ByteField("offset") : 0;
        var occurrence = operation is "x" or "y" ? ByteField("occurrence") : 0;
        var fallback = operation is "x" or "y" ? ByteField("default") : 0;
        return records.Select(record =>
        {
            if (operation == "bits")
            {
                if (rowIndex >= record.Rows.Length || offset >= record.Rows[0].Length)
                    throw error($"{location} select is outside record '{record.Id}' dimensions");
                var bits = 0;
                for (var bit = 0; bit < 8 && offset + bit < record.Rows[0].Length; bit++)
                    if (symbols.Contains(record.Rows[rowIndex][offset + bit])) bits |= 1 << bit;
                return (byte)bits;
            }
            var matches = record.Rows.SelectMany((row, y) => row.Select((character, x) => (character, x, y)))
                .Where(cell => symbols.Contains(cell.character)).ToArray();
            if (operation == "count")
            {
                if (matches.Length > 255) throw error($"{location} count for record '{record.Id}' exceeds byte range 0..255");
                return (byte)matches.Length;
            }
            return (byte)(occurrence >= matches.Length ? fallback : operation == "x" ? matches[occurrence].x : matches[occurrence].y);
        }).ToArray();
    }

    private static string RequiredString(JsonElement element, string field, string location, Func<string, InvalidOperationException> error) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var value)
        && value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(value.GetString())
            ? value.GetString()! : throw error($"{location} must declare a non-empty string '{field}'");

    private static bool IsIdentifier(string value) => !string.IsNullOrEmpty(value)
        && (value[0] == '_' || char.IsAsciiLetter(value[0]))
        && value.Skip(1).All(character => character == '_' || char.IsAsciiLetterOrDigit(character));

    private static bool TryGetByteValue(this JsonElement value, out byte result)
    {
        result = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetByte(out result);
    }

    private static void RejectDuplicateProperties(JsonElement element, string location, Func<string, InvalidOperationException> error)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw error($"JSON property '{location}.{property.Name}' is declared more than once");
                RejectDuplicateProperties(property.Value, location + "." + property.Name, error);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var child in element.EnumerateArray()) RejectDuplicateProperties(child, $"{location}[{index++}]", error);
        }
    }

    private sealed record TextRecord(string Id, string[] Rows, string Alphabet);
}
