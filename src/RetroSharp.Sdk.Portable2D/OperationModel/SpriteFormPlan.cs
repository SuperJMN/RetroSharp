namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>How a target shows a character whose frames are also the drawings of its parts (<see cref="SpriteParts"/>).</summary>
public enum SpriteForm
{
    /// <summary>Each frame stored as one picture.</summary>
    Whole,

    /// <summary>Each frame drawn from the drawings of its parts, each stored once.</summary>
    Parts,
}

/// <summary>
/// What a target gives the choice of a character's form as data: the form it starts from and the limits one draw of the
/// character has to fit, the sprites of its table, those it shows on a line and the sprite pixels it shows on a line.
/// </summary>
public sealed record SpriteFormTarget(string Name, SpriteForm StartsFrom, int Sprites, int SpritesOnALine, int SpritePixelsOnALine);

/// <summary>A hardware sprite of a frame as the limits see it: its first row from the frame's origin and its size in pixels.</summary>
public readonly record struct SpriteFormPiece(int Y, int Width, int Height);

/// <summary>
/// What a character takes on a target in one form: its tiles, its bytes of ROM with its tables, and the hardware sprites
/// of each frame. <paramref name="Refused"/> says why the form cannot be used whatever its size. The bytes are null on a
/// target that does not tell those of a character's lists of pieces from the rest.
/// </summary>
public sealed record SpriteFormCost(SpriteForm Form, int Tiles, int? RomBytes, IReadOnlyList<IReadOnlyList<SpriteFormPiece>> Frames, string? Refused = null)
{
    /// <summary>The hardware sprites of the frame with the most.</summary>
    public int Sprites => Frames.Select(frame => frame.Count).DefaultIfEmpty().Max();

    /// <summary>The most hardware sprites a frame puts on one line.</summary>
    public int SpritesOnALine => Lines(_ => 1);

    /// <summary>The most sprite pixels a frame puts on one line.</summary>
    public int SpritePixelsOnALine => Lines(piece => piece.Width);

    private int Lines(Func<SpriteFormPiece, int> weight) =>
        Frames.SelectMany(frame => frame.Select(piece => frame.Where(other => other.Y <= piece.Y && piece.Y < other.Y + other.Height).Sum(weight))).DefaultIfEmpty().Max();

    /// <summary>The form, as the build report and the diagnostics name it.</summary>
    public string Named => Form == SpriteForm.Parts ? "in parts" : "whole";

    /// <summary>What keeps the form from <paramref name="target"/>, or null when one draw of the character fits it.</summary>
    public string? Breaks(SpriteFormTarget target)
    {
        string? Past(int taken, int limit, string what) => taken > limit ? $"{Named} it takes {taken} {what}, of {limit}" : null;
        return Refused
            ?? Past(Sprites, target.Sprites, "hardware sprites")
            ?? Past(SpritesOnALine, target.SpritesOnALine, "hardware sprites on a line")
            ?? Past(SpritePixelsOnALine, target.SpritePixelsOnALine, "sprite pixels on a line");
    }
}

/// <summary>A character with parts, as its sheet and what a target measures that each form takes.</summary>
public sealed record SpriteFormCharacter(SpriteSheet Sheet, SpriteFormCost Whole, SpriteFormCost Parts);

/// <summary>The form of a character, what decided it, and what the other form would take, or null on a target that has only one.</summary>
public sealed record SpriteFormChoice(string Name, SpriteFormCost Chosen, SpriteFormCost? Other, string DecidedBy)
{
    public SpriteForm Form => Chosen.Form;
}

/// <summary>
/// The choice of each character's form, one rule for every target that has both: the form the target starts from when it fits the
/// target's limits, the other one when it does not, and an error with what both take when neither fits. The target
/// measures what each form takes and what the program's draws take with the forms it is asked about; it chooses nothing.
/// </summary>
public static class SpriteFormPlan
{
    /// <summary>
    /// The form of each of <paramref name="characters"/>, by its symbol. In parts needs the drawings to show what the
    /// flattened frames show, one draw of the character to fit the target's limits, and the draws of the program to fit
    /// them with the forms so chosen: <paramref name="programBreaks"/> says what they pass with the forms it is given,
    /// whole for a symbol it is not given, or null when they fit. When they do not, no character is drawn in parts.
    /// </summary>
    public static IReadOnlyDictionary<string, SpriteFormChoice> Choose(
        SpriteFormTarget target, IReadOnlyList<SpriteFormCharacter> characters, Func<IReadOnlyDictionary<string, SpriteForm>, string?> programBreaks)
    {
        Dictionary<string, SpriteFormChoice> All(string? refused) => characters.ToDictionary(character => character.Sheet.Symbol, character =>
        {
            var sheet = character.Sheet;
            var mixes = sheet.Parts is { SamePicture: false } ? "translucent pixels of one part lie over another, and separate sprites cannot mix them" : null;
            return Choose(target, sheet.Name, sheet.SourcePath, character.Whole, character.Parts with { Refused = mixes ?? character.Parts.Refused ?? refused });
        });
        var choices = All(null);
        if (choices.Values.All(choice => choice.Form != SpriteForm.Parts)) return choices;
        return programBreaks(choices.ToDictionary(choice => choice.Key, choice => choice.Value.Form)) is { } broken ? All(broken) : choices;
    }

    /// <summary>
    /// The form of the character <paramref name="name"/>, whose art is at <paramref name="sourcePath"/>, between
    /// <paramref name="whole"/> and <paramref name="parts"/>.
    /// </summary>
    private static SpriteFormChoice Choose(SpriteFormTarget target, string name, string sourcePath, SpriteFormCost whole, SpriteFormCost parts)
    {
        var (first, second) = target.StartsFrom == SpriteForm.Parts ? (parts, whole) : (whole, parts);
        if (first.Breaks(target) is not { } broken)
        {
            return new SpriteFormChoice(name, first, second, $"{target.Name} starts from a character {first.Named}, and it fits");
        }

        if (second.Breaks(target) is not { } alsoBroken) return new SpriteFormChoice(name, second, first, broken);
        throw ResourceFiles.Error(sourcePath, DiagnosticCodes.ResourceLimitExceeded,
            $"{target.Name} sprite '{name}' fits in neither form: {broken}; {alsoBroken}. Give its frames fewer or narrower parts, or split it into several sprites.");
    }

    /// <summary>The build report's <c>spriteForms</c> section: each character of <paramref name="choices"/> with its form and costs, or none without any.</summary>
    public static IEnumerable<BuildReportSection> Report(IReadOnlyCollection<SpriteFormChoice> choices) => choices.Count == 0 ? [] :
        [new("spriteForms", choices.Select(choice => new BuildReportSpriteForm(choice.Name, choice.DecidedBy, Cost(choice.Chosen), choice.Other is { } other ? Cost(other) : null)).ToArray())];

    private static BuildReportSpriteFormCost Cost(SpriteFormCost cost) =>
        new(cost.Named, cost.Tiles, cost.RomBytes, cost.Sprites, cost.SpritesOnALine, cost.SpritePixelsOnALine);
}

/// <summary>A character in the build report's <c>spriteForms</c> section: its form, what decided it, and the other form if the console has it.</summary>
public sealed record BuildReportSpriteForm(string Name, string DecidedBy, BuildReportSpriteFormCost Chosen, BuildReportSpriteFormCost? Other);

/// <summary>What a form takes: tiles, bytes of ROM with its tables if the console tells them, and the most sprites in a frame, on a line, and sprite pixels on a line.</summary>
public sealed record BuildReportSpriteFormCost(string Form, int Tiles, int? RomBytes, int Sprites, int SpritesOnALine, int SpritePixelsOnALine);
