namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;

/// <summary>
/// Statements that read a value's ROM columns into locals, and the expression of the value. Call is a
/// one-byte read as one expression, the table call itself, for a helper that returns it.
/// </summary>
internal sealed record Portable2DRead(string Statements, string Expression, string? Call = null)
{
    public string Value => Call ?? Expression;
}

/// <summary>
/// The ROM columns the Portable2D code built on Tiled object layers reads: one value per object, which a Tiled
/// property gives a scalar field (<see cref="ScalarValue"/>),
/// a literal when every object agrees, otherwise a byte table the host declares (1..256 bytes) with its
/// lookup <c>u8 name(u8 index)</c>, which generated source reads into a local first, since a table
/// is read only as the whole value a local takes. A column read in two places is declared once.
/// </summary>
internal sealed class Portable2DRomColumns(Action<string, byte[]> declareTable)
{
    private readonly HashSet<string> tables = new(StringComparer.Ordinal);

    // A byte column read at index into local, which the statements declare when declare is set.
    public Portable2DRead Byte(string name, int[] values, string index, string local, bool declare = false)
    {
        if (values.Distinct().Count() == 1)
            return new Portable2DRead("", Literal(values[0]));
        if (tables.Add(name))
        {
            declareTable(name, values.Select(value => checked((byte)value)).ToArray());
        }

        return new Portable2DRead($"{(declare ? "u8 " : "")}{local} = {name}({index}); ", local, $"{name}({index})");
    }

    // A word column, as a low byte column and a high one unless every high byte is zero.
    public Portable2DRead Word(string name, int[] values, bool signed, string index, string low = "low", string high = "high", bool declare = false)
    {
        var type = signed ? "i16" : "u16";
        if (values.Distinct().Count() <= 1)
            return new Portable2DRead("", $"({type})({Literal(values.FirstOrDefault())})");
        var lowRead = Low(name, values, index, low, declare);
        if (values.All(value => ((value >> 8) & 0xFF) == 0))
            return new Portable2DRead(lowRead.Statements, $"({type}){lowRead.Expression}");
        var highRead = High(name, values, index, high, declare);
        return new Portable2DRead(lowRead.Statements + highRead.Statements, $"({type})((u16){highRead.Expression} * 256 + {lowRead.Expression})");
    }

    // A word column with a row for each frame of a sprite, by the frame of a call: as Word reads it where a byte numbers them,
    // and otherwise in tables of 256 rows, which the frame's high byte chooses among.
    public Portable2DRead Frames(string name, int[] values, bool signed, string frame, string low, string high)
    {
        if (values.Length <= Portable2DSprites.ByteFrames || values.Distinct().Count() == 1)
            return Word(name, values, signed, $"(u8){frame}", low, high, declare: true);
        var pages = values.Chunk(Portable2DSprites.ByteFrames).ToArray();
        var wide = values.Any(value => ((value >> 8) & 0xFF) != 0);
        var branches = pages.Select((page, index) =>
            (index == pages.Length - 1 ? "" : $"if ((u16){frame} < {Literal((index + 1) * Portable2DSprites.ByteFrames)}) ")
            + $"{{ {low} = {Low($"{name}_{index}_", page, $"(u8){frame}").Value}; {(wide ? $"{high} = {High($"{name}_{index}_", page, $"(u8){frame}").Value}; " : "")}}}");
        return new Portable2DRead(
            $"u8 {low} = 0; {(wide ? $"u8 {high} = 0; " : "")}{string.Join(" else ", branches)} ",
            $"({(signed ? "i16" : "u16")}){(wide ? $"((u16){high} * 256 + {low})" : low)}");
    }

    // The low byte column of the word column name, which Word reads too, so a reader of the low bytes alone shares its table.
    public Portable2DRead Low(string name, int[] values, string index, string low = "low", bool declare = false) =>
        Byte($"{name}0", values.Select(value => value & 0xFF).ToArray(), index, low, declare);

    // The high byte column of the word column name, as Low.
    public Portable2DRead High(string name, int[] values, string index, string high = "high", bool declare = false) =>
        Byte($"{name}1", values.Select(value => (value >> 8) & 0xFF).ToArray(), index, high, declare);

    // A scalar field's column read at index: a bool or an i8 is a literal when every value agrees, otherwise a byte column
    // into local, which a bool tests and an i8 casts; a u16 or an i16 is a word column into low and high; a u8 a byte column.
    public Portable2DRead Scalar(string name, string scalar, int[] values, string index, string local, string low, string high, bool declare = false) => scalar switch
    {
        "bool" when values.Distinct().Count() == 1 => new Portable2DRead("", values[0] != 0 ? "true" : "false"),
        "bool" => Byte(name, values, index, local, declare) with { Expression = $"{local} != 0" },
        "i8" when values.Distinct().Count() == 1 => new Portable2DRead("", Literal(values[0])),
        "i8" => Byte(name, values.Select(value => value & 0xFF).ToArray(), index, local, declare) with { Expression = $"(i8){local}" },
        "u16" => Word(name, values, signed: false, index, low, high, declare),
        "i16" => Word(name, values, signed: true, index, low, high, declare),
        _ => Byte(name, values, index, local, declare),
    };

    public static string Literal(int value) => value.ToString(CultureInfo.InvariantCulture);

    // A layer name as a string literal of a generated document.
    public static string Literal(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    // The value a Tiled property's text gives a field of the scalar type, or an error message: a bool
    // takes true, false, 0 or 1, an integer must fit its type.
    public static (int Value, string? Error) ScalarValue(string where, string fieldName, string fieldType, string scalar, string text)
    {
        if (scalar == "bool")
        {
            if (bool.TryParse(text, out var flag))
                return (flag ? 1 : 0, null);
            if (text is "0" or "1")
                return (text == "1" ? 1 : 0, null);
            return (0, $"{where} is '{text}'; field '{fieldName}' is a bool.");
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return (0, $"{where} is '{text}'; field '{fieldName}' is an integer ({fieldType}).");
        var (min, max) = scalar switch
        {
            "u8" => (0, 255),
            "i8" => (-128, 127),
            "u16" => (0, 65535),
            _ => (-32768, 32767),
        };
        return value < min || value > max
            ? (0, $"{where} is {value}; field '{fieldName}' ({fieldType}) holds {min} to {max}.")
            : (value, null);
    }
}
