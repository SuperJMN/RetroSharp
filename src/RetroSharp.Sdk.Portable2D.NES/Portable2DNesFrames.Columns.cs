namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

internal sealed partial class Portable2DNesFrames
{
    /// <summary>
    /// The animated cells of a world that the column prepare gives their current frame, for a Tiled
    /// animation that rewrites name-table tiles (ADR 0015, migration step 4): the cells of the
    /// animation's runs, by the column they lie in, each with its row, its animation and its subcell.
    /// The runs alone define them; where runs overlap, the last one's cell wins. Only the rows a column
    /// payload holds count. For a single packed scene, the tables live in the pinned R7 bank; when multiple
    /// packed activation scenes share Bank 1 (#4572), each scene's tables live in its R6 tables block and the
    /// 6-byte header is copied into RAM (<see cref="Portable2DNesRam.WorldPackTablesBlock.ActiveColumnAnimationHeader"/>):
    /// a header (the first column with a cell, the column after the last,
    /// and where the column map would start for column 0), two bytes per column with the address of its
    /// cell list (high byte 0 for none), the lists, identical ones shared, and the frames of the
    /// animations the lists name. A list is the offset just past its last cell, then per cell its row,
    /// the address of its subcell's tile in its animation's first frame, and its animation; the tile of
    /// frame f lies f times the metatile's cells further.
    /// </summary>
    internal sealed record ColumnsTable(
        int FirstColumn,
        IReadOnlyList<IReadOnlyList<ColumnsTable.Entry>> Columns,
        IReadOnlyDictionary<int, byte[]> Frames)
    {
        internal const int HeaderBytes = 6;
        private const int EntryBytes = 4;

        /// <summary>An animated cell of a column: its row, its animation and its subcell in the metatile.</summary>
        internal readonly record struct Entry(int Row, int AnimationId, int Subcell);

        /// <summary>The tables of a world without animated cells: a header whose columns end where they start.</summary>
        private static byte[] EmptyTables { get; } = new byte[HeaderBytes];

        /// <summary>
        /// The animated cells of <paramref name="pack"/> from the runs of <paramref name="animations"/>,
        /// or null when it has no animation that rewrites tiles or no run in the rows a column holds.
        /// </summary>
        internal static ColumnsTable? Create(WorldPack pack, NesTiledAnimationPlan? animations)
        {
            if (animations is not { RewritesTiles: true })
            {
                return null;
            }

            var descriptor = pack.Descriptor;
            var cellCount = descriptor.MetatileWidth * descriptor.MetatileHeight;
            if (animations.Definitions.Any(definition => definition.Frames.Any(frame => frame.TileIds.Length != cellCount)))
            {
                throw new InternalCompilerError("Every frame of a NES Tiled animation holds one tile per subcell of the scene's metatile.");
            }

            var rows = Math.Min(descriptor.HardwareHeight, NesPackedCameraRuntime.MaximumColumnPayloadLength);
            var cells = new SortedDictionary<int, SortedDictionary<int, Entry>>();
            foreach (var run in animations.Runs)
            {
                for (var offset = 0; offset < run.SubcellIndices.Count; offset++)
                {
                    var x = run.HardwareX + offset;
                    if (x < 0 || x >= descriptor.HardwareWidth || run.HardwareY < 0 || run.HardwareY >= rows)
                    {
                        continue;
                    }

                    if (!cells.TryGetValue(x, out var column))
                    {
                        column = [];
                        cells[x] = column;
                    }

                    column[run.HardwareY] = new Entry(run.HardwareY, run.AnimationId, run.SubcellIndices[offset]);
                }
            }

            if (cells.Count == 0)
            {
                return null;
            }

            var first = cells.Keys.First();
            var last = cells.Keys.Last();
            var columns = Enumerable.Range(first, last - first + 1)
                .Select(x => cells.TryGetValue(x, out var column) ? (IReadOnlyList<Entry>)column.Values.ToArray() : [])
                .ToArray();
            var named = columns.SelectMany(column => column).Select(entry => entry.AnimationId).ToHashSet();
            var frames = animations.Definitions
                .Where(definition => named.Contains(definition.Id))
                .ToDictionary(definition => definition.Id, definition => definition.Frames.SelectMany(frame => frame.TileIds).ToArray());
            return new ColumnsTable(first, columns, frames);
        }

        /// <summary>The tables of this world's animated cells, placed at <paramref name="address"/>.</summary>
        internal byte[] Tables(int address)
        {
            var mapAddress = address + HeaderBytes;
            var listsAddress = mapAddress + Columns.Count * 2;
            var lists = new List<IReadOnlyList<Entry>>();
            var listOffsets = new Dictionary<string, int>(StringComparer.Ordinal);
            var columnLists = new int[Columns.Count];
            var listsLength = 0;
            for (var index = 0; index < Columns.Count; index++)
            {
                var column = Columns[index];
                if (column.Count == 0)
                {
                    columnLists[index] = -1;
                    continue;
                }

                var key = string.Join(';', column.Select(entry => $"{entry.Row},{entry.AnimationId},{entry.Subcell}"));
                if (!listOffsets.TryGetValue(key, out var offset))
                {
                    offset = listsLength;
                    listOffsets[key] = offset;
                    lists.Add(column);
                    listsLength += 1 + column.Count * EntryBytes;
                }

                columnLists[index] = offset;
            }

            var framesAddress = new Dictionary<int, int>();
            var framesBytes = new List<byte>();
            foreach (var (id, tiles) in Frames.OrderBy(pair => pair.Key))
            {
                framesAddress[id] = listsAddress + listsLength + framesBytes.Count;
                framesBytes.AddRange(tiles);
            }

            var mapBase = (mapAddress - FirstColumn * 2) & 0xFFFF;
            var end = FirstColumn + Columns.Count;
            var bytes = new List<byte>
            {
                (byte)FirstColumn,
                (byte)(FirstColumn >> 8),
                (byte)end,
                (byte)(end >> 8),
                (byte)mapBase,
                (byte)(mapBase >> 8),
            };
            foreach (var offset in columnLists)
            {
                var listAddress = offset < 0 ? 0 : checked(listsAddress + offset);
                bytes.Add((byte)listAddress);
                bytes.Add(checked((byte)(listAddress >> 8)));
            }

            foreach (var list in lists)
            {
                bytes.Add(checked((byte)(1 + list.Count * EntryBytes)));
                foreach (var entry in list)
                {
                    var tile = checked(framesAddress[entry.AnimationId] + entry.Subcell);
                    bytes.Add(checked((byte)entry.Row));
                    bytes.Add((byte)tile);
                    bytes.Add(checked((byte)(tile >> 8)));
                    bytes.Add(checked((byte)entry.AnimationId));
                }
            }

            bytes.AddRange(framesBytes);
            return [.. bytes];
        }

        /// <summary>The tables of <paramref name="animation"/>, or of no animated cell, at <paramref name="address"/>.</summary>
        internal static byte[] TablesOf(ColumnsTable? animation, int address) =>
            animation?.Tables(address) ?? EmptyTables;

        /// <summary>
        /// Points <paramref name="pointer"/> at the cell list of the column whose number is the word at
        /// <paramref name="columnLow"/> and <paramref name="columnHigh"/>, in the active world's tables, with Y 0;
        /// jumps to <paramref name="none"/> when the column holds no animated cell. Uses A, X and Y.
        /// </summary>
        internal static void EmitFindColumnList(INesCodeBuilder builder, ushort columnLow, ushort columnHigh, byte pointer, string none)
        {
            var tables = NesWorldPackRuntimeEmitter.ColumnAnimationLabel;
            builder.LoadAAbsolute(columnLow);
            builder.CompareAbsolute(tables, 0);
            builder.LoadAAbsolute(columnHigh);
            builder.SubtractAbsolute(tables, 1);
            builder.JumpIf(0x90, none); // BCC: before the first column
            builder.LoadAAbsolute(columnLow);
            builder.CompareAbsolute(tables, 2);
            builder.LoadAAbsolute(columnHigh);
            builder.SubtractAbsolute(tables, 3);
            builder.JumpIf(0xB0, none); // BCS: past the last

            // The column's two bytes in the map: twice the column past the map's start for column 0.
            builder.LoadAAbsolute(columnLow);
            builder.ShiftLeftA();
            builder.TransferAToX();
            builder.LoadAAbsolute(columnHigh);
            builder.RotateLeftA();
            builder.TransferAToY();
            builder.TransferXToA();
            builder.ClearCarry();
            builder.AddAbsolute(tables, 4);
            builder.StoreAZeroPage(pointer);
            builder.TransferYToA();
            builder.AddAbsolute(tables, 5);
            builder.StoreAZeroPage((byte)(pointer + 1));
            builder.LoadYImmediate(1);
            builder.LoadAIndirectY(pointer);
            builder.JumpIf(0xF0, none); // BEQ: no animated cell
            builder.TransferAToX();
            builder.DecrementY();
            builder.LoadAIndirectY(pointer);
            builder.StoreAZeroPage(pointer);
            builder.StoreXZeroPage((byte)(pointer + 1));
        }
    }
}
