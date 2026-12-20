namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Where a Z80-family target keeps what <see cref="Z80FamilySpriteTable"/> knows of its sprite table (ADR 0016 D3.2).
/// </summary>
/// <param name="Cursor">The byte of the next entry a pass takes.</param>
/// <param name="Mark">The byte of the period's mark.</param>
/// <param name="PassMarks">For each hardware sprite, the byte of the mark of the period in which the pass it starts last took entries.</param>
/// <param name="PassEntries">For each hardware sprite, the byte of the first entry that pass took, at the same place of another page as its mark.</param>
/// <param name="PublishedEnd">
/// On a target whose publication copies the whole table, the byte of the cursor at the last one, up to which the table
/// may still show sprites; none on a target that publishes only the entries taken.
/// </param>
public sealed record Z80FamilySpriteTableLayout(ushort Cursor, ushort Mark, ushort PassMarks, ushort PassEntries, ushort? PublishedEnd);

/// <summary>
/// What a Z80-family target's sprite table is, which the shared table (<see cref="Z80FamilySpriteTable"/>) and piece
/// emission (<see cref="Z80FamilySpritePieces"/>) both read (ADR 0016 D3.2): the builder, where the table keeps each
/// sprite's Y, the Y that hides a sprite, the sprites it holds and the state of its entries. The target publishes the
/// table itself and calls the end of the period for each publication.
/// </summary>
public interface IZ80FamilySpriteTablePrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    /// <summary>The Y byte of the first hardware sprite in the target's sprite table, which starts a page.</summary>
    ushort FirstY { get; }

    /// <summary>The bytes from one sprite's Y to the next one's.</summary>
    int YStride { get; }

    /// <summary>The Y that keeps a sprite off the screen.</summary>
    byte HiddenY { get; }

    /// <summary>The hardware sprites the table holds.</summary>
    int HardwareSprites { get; }

    /// <summary>The first entry the draws take: those before it are held apart from the draws.</summary>
    int FirstEntry { get; }

    Z80FamilySpriteTableLayout Table { get; }
}
