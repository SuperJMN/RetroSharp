namespace RetroSharp.Sdk;

using System.Text;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Reads immutable byte tables and fixed byte projections of project-owned ASCII records.</summary>
public static class ProjectImmutableDataReader
{
    /// <summary>Produces logical tables in declaration order; paths are diagnostic identities only.</summary>
    public static IReadOnlyList<ProjectImmutableDataTable> Read(string name, string declaredPath, string source, string? resolvedPath = null)
    {
        var file = new SourceFile(resolvedPath ?? declaredPath, source);
        var utf8 = Encoding.UTF8.GetBytes(source);
        CompilerDiagnosticException Error(JsonElement at, string detail) =>
            Diagnostics.Error(JsonLocations.OfValue(file, utf8, at), DiagnosticCodes.ProjectFieldInvalid,
                $"Project immutable data '{declaredPath}' {detail}.");

        try
        {
            using var document = JsonDocument.Parse(utf8);
            var root = document.RootElement;
            ValidateJson(root, file, utf8, Error);
            if (!IsIdentifier(name)) throw Error(root, $"name '{name}' is not a valid RetroSharp identifier. Use letters, digits and underscores, starting with a letter or underscore");
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tables", out var definitions))
                throw Error(root, "must contain a 'tables' array");
            if (definitions.ValueKind != JsonValueKind.Array) throw Error(definitions, "must contain a 'tables' array");
            var records = ReadRecords(root, Error);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var tables = new List<ProjectImmutableDataTable>();
            foreach (var definition in definitions.EnumerateArray())
            {
                var tableName = RequiredString(definition, "name", "each table", Error);
                if (!IsIdentifier(tableName)) throw Error(definition.GetProperty("name"), $"table name '{tableName}' is not a valid RetroSharp identifier. Use letters, digits and underscores, starting with a letter or underscore");
                if (!names.Add(tableName)) throw Error(definition.GetProperty("name"), $"table '{tableName}' is declared more than once. Give each table a unique name");
                var location = $"table '{tableName}'";
                var hasValues = definition.TryGetProperty("values", out var values);
                var hasSelect = definition.TryGetProperty("select", out var select);
                if (hasValues == hasSelect) throw Error(definition, $"{location} must declare exactly one of 'values' or 'select'");
                byte[] bytes;
                if (hasValues)
                {
                    if (values.ValueKind != JsonValueKind.Array) throw Error(values, $"{location} must contain a 'values' array");
                    bytes = values.EnumerateArray().Select((value, index) =>
                    {
                        if (!value.TryGetByteValue(out var result)) throw Error(value, $"{location} value {index} is outside byte range 0..255");
                        return result;
                    }).ToArray();
                }
                else
                {
                    if (records.Count == 0) throw Error(select, $"{location} select requires non-empty 'records'");
                    bytes = Project(select, records, location, Error);
                }
                if (CompilerGeneratedRomTable.ProblemOf($"{name}_{tableName}", bytes.Length) is { } problem) throw Error(hasValues ? values : select, $"{location}: {problem}");
                tables.Add(new ProjectImmutableDataTable($"{name}_{tableName}", declaredPath, bytes));
            }
            if (tables.Count == 0) throw Error(definitions, "must declare at least one table");
            return tables;
        }
        catch (JsonException exception)
        {
            throw Diagnostics.Error(JsonLocations.Of(file, exception), DiagnosticCodes.ProjectManifestInvalid,
                $"Project immutable data '{declaredPath}' is not valid JSON. Correct the JSON syntax here.");
        }
    }

    private static List<TextRecord> ReadRecords(JsonElement root, Func<JsonElement, string, CompilerDiagnosticException> error)
    {
        var records = new List<TextRecord>();
        if (!root.TryGetProperty("records", out var elements)) return records;
        if (elements.ValueKind != JsonValueKind.Array || elements.GetArrayLength() is 0 or > 255)
            throw error(elements, "'records' must contain 1..255 records");
        var alphabet = RequiredString(root, "alphabet", "artifact with records", error);
        if (alphabet.Any(character => character > 127) || alphabet.Distinct().Count() != alphabet.Length)
            throw error(root.GetProperty("alphabet"), "'alphabet' must contain distinct ASCII characters");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in elements.EnumerateArray())
        {
            var id = RequiredString(element, "id", "each record", error);
            if (!ids.Add(id)) throw error(element.GetProperty("id"), $"record '{id}' is declared more than once. Give each record a unique id");
            var location = $"record '{id}'";
            if (!element.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array
                || rows.GetArrayLength() is 0 or > 255) throw error(rows.ValueKind == JsonValueKind.Undefined ? element : rows, $"{location} must contain 1..255 rows");
            var strings = rows.EnumerateArray().Select((row, index) =>
            {
                if (row.ValueKind != JsonValueKind.String || row.GetString()!.Length is 0 or > 255)
                    throw error(row, $"{location} row {index} must contain 1..255 ASCII characters");
                var text = row.GetString()!;
                for (var column = 0; column < text.Length; column++)
                    if (!alphabet.Contains(text[column])) throw error(row, $"{location} row {index} column {column} contains a character outside 'alphabet'. Replace it or add it to 'alphabet'");
                return text;
            }).ToArray();
            for (var index = 1; index < strings.Length; index++)
                if (strings[index].Length != strings[0].Length) throw error(rows[index], $"{location} rows must have equal lengths");
            records.Add(new TextRecord(id, strings, alphabet));
        }
        return records;
    }

    private static byte[] Project(JsonElement select, IReadOnlyList<TextRecord> records, string location,
        Func<JsonElement, string, CompilerDiagnosticException> error)
    {
        var operation = RequiredString(select, "operation", location + " select", error);
        var symbols = RequiredString(select, "symbols", location + " select", error);
        if (symbols.Distinct().Count() != symbols.Length || symbols.Any(character => !records[0].Alphabet.Contains(character)))
            throw error(select.GetProperty("symbols"), $"{location} select symbols must be distinct members of 'alphabet'");
        string[] fields = operation switch
        {
            "bits" => ["operation", "symbols", "row", "offset"],
            "count" => ["operation", "symbols"],
            "x" or "y" => ["operation", "symbols", "occurrence", "default"],
            _ => throw error(select.GetProperty("operation"), $"{location} select operation '{operation}' is unsupported. Use 'bits', 'count', 'x' or 'y'"),
        };
        foreach (var property in select.EnumerateObject())
            if (!fields.Contains(property.Name)) throw error(property.Value, $"{location} select field '{property.Name}' is unsupported for '{operation}'. Remove that field");
        int ByteField(string field) => select.TryGetProperty(field, out var value) && value.TryGetByteValue(out var result)
            ? result : throw error(value.ValueKind == JsonValueKind.Undefined ? select : value, $"{location} select '{field}' must be a byte value 0..255");
        var rowIndex = operation == "bits" ? ByteField("row") : 0;
        var offset = operation == "bits" ? ByteField("offset") : 0;
        var occurrence = operation is "x" or "y" ? ByteField("occurrence") : 0;
        var fallback = operation is "x" or "y" ? ByteField("default") : 0;
        return records.Select(record =>
        {
            if (operation == "bits")
            {
                if (rowIndex >= record.Rows.Length || offset >= record.Rows[0].Length)
                    throw error(select.GetProperty(rowIndex >= record.Rows.Length ? "row" : "offset"),
                        $"{location} select is outside record '{record.Id}' dimensions. Use a row below {record.Rows.Length} and an offset below {record.Rows[0].Length}");
                var bits = 0;
                for (var bit = 0; bit < 8 && offset + bit < record.Rows[0].Length; bit++)
                    if (symbols.Contains(record.Rows[rowIndex][offset + bit])) bits |= 1 << bit;
                return (byte)bits;
            }
            var matches = record.Rows.SelectMany((row, y) => row.Select((character, x) => (character, x, y)))
                .Where(cell => symbols.Contains(cell.character)).ToArray();
            if (operation == "count")
            {
                if (matches.Length > 255) throw error(select, $"{location} count for record '{record.Id}' exceeds byte range 0..255. Select fewer symbols or split the record");
                return (byte)matches.Length;
            }
            return (byte)(occurrence >= matches.Length ? fallback : operation == "x" ? matches[occurrence].x : matches[occurrence].y);
        }).ToArray();
    }

    private static string RequiredString(JsonElement element, string field, string location, Func<JsonElement, string, CompilerDiagnosticException> error)
    {
        var value = default(JsonElement);
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out value)
            && value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(value.GetString()))
            return value.GetString()!;
        throw error(value.ValueKind == JsonValueKind.Undefined ? element : value, $"{location} must declare a non-empty string '{field}'");
    }

    private static bool IsIdentifier(string value) => !string.IsNullOrEmpty(value)
        && (value[0] == '_' || char.IsAsciiLetter(value[0]))
        && value.Skip(1).All(character => character == '_' || char.IsAsciiLetterOrDigit(character));

    private static bool TryGetByteValue(this JsonElement value, out byte result)
    {
        result = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetByte(out result);
    }

    private static void ValidateJson(JsonElement root, SourceFile file, byte[] utf8, Func<JsonElement, string, CompilerDiagnosticException> error)
    {
        Visit(root, "$");

        void Visit(JsonElement element, string location)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    var name = Decode(property.Value, property);
                    if (!names.Add(name)) throw error(property.Value, $"JSON property '{location}.{name}' is declared more than once. Keep only one value");
                    Visit(property.Value, location + "." + name);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var child in element.EnumerateArray()) Visit(child, $"{location}[{index++}]");
            }
            else if (element.ValueKind == JsonValueKind.String)
            {
                Decode(element);
            }
        }

        // JsonDocument defers checking Unicode escapes until the name or string is decoded.
        string Decode(JsonElement value, JsonProperty? property = null)
        {
            try
            {
                return property?.Name ?? value.GetString()!;
            }
            catch (InvalidOperationException)
            {
                var at = property is { } key ? JsonLocations.OfInvalidName(file, utf8, key) : JsonLocations.OfValue(file, utf8, value);
                throw Diagnostics.Error(at, DiagnosticCodes.ProjectManifestInvalid,
                    "Invalid Unicode escape in project immutable data. Write the character directly or supply both halves of the surrogate pair.");
            }
        }
    }

    private sealed record TextRecord(string Id, string[] Rows, string Alphabet);
}
