namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RetroSharp.TestFixtures;
using Xunit;

public sealed partial class ChangedCellQueryCostTests
{
    // One xUnit case per group so that a failure still leaves the other groups' observations.
    public static TheoryData<string, string, string> SweepGroups()
    {
        var groups = new TheoryData<string, string, string>();
        foreach (var target in FrameBudgetBuilds.TilemapTargets)
        {
            foreach (var query in new[] { "aabb", "touch" })
            {
                groups.Add(target, query, "beside");
                groups.Add(target, query, "inside");
            }
        }

        var keys = groups.Select(row => (row[0], row[1], row[2])).ToArray();
        Assert.Equal(16, keys.Length);
        Assert.Equal(16, keys.Distinct().Count());
        return groups;
    }

    [Theory]
    [MemberData(nameof(SweepGroups))]
    public void Every_sorted_position_keeps_the_query_within_budget(string target, string query, string location)
    {
        var inside = location == "inside";
        var limit = (inside ? MaxPassed : MaxWalked)[target];
        var column = inside ? 18 : 25;
        var tile = inside ? "grass" : "chest-open";
        var one = MeasureList(target, query, column, tile, null);
        // #226, original compiler and SDK. Keep both growth checks independent even after
        // removal of the native walk. NES TouchTiles takes one extra cycle over 30 steps.
        var (nativeQ1, fromNativeLimit) = (target, query, inside) switch
        {
            ("gb", "aabb", false) => (2824, 2800),
            ("gb", "touch", false) => (4988, 2800),
            ("gb", "aabb", true) => (7464, 3500),
            ("gb", "touch", true) => (9840, 3500),
            ("nes", "aabb", false) => (1649, 950),
            ("nes", "touch", false) => (2217, 950),
            ("nes", "aabb", true) => (3121, 1100),
            ("nes", "touch", true) => (3814, 1100),
            ("sms" or "gg", "aabb", false) => (1499, 2400),
            ("sms" or "gg", "touch", false) => (3541, 2400),
            ("sms" or "gg", "aabb", true) => (4580, 3200),
            ("sms" or "gg", "touch", true) => (6481, 3200),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        var nativeTotal = nativeQ1 * FullList.MeasuredSteps + (target == "nes" && query == "touch" ? 1 : 0);
        var positions = Enumerable.Range(1, 25).Select(position =>
            Compare(position, MeasureList(target, query, column, tile, position), one, nativeTotal)).ToArray();

        var distinct = positions.Select(row => row.ActualPosition).Distinct().Count();
        Save($"source-{target}-{query}-{location}", new
        {
            Implementation = "source", target, query, location, column, tile, limit,
            WarmupSteps = FullList.WarmupSteps, MeasuredSteps = FullList.MeasuredSteps,
            Count = positions.Length, distinct, one, NativeQ1 = (double)nativeTotal / FullList.MeasuredSteps, fromNativeLimit, positions,
        });

        var worst = positions.MaxBy(row => row.Growth)!;
        output.WriteLine($"{target} {query} {location}: {distinct} positions, worst at {worst.Position}: Q(1) {one.Q}, Q(25) {worst.Full.Q}, growth {worst.Growth}, limit {limit}.");
        Assert.Equal(Enumerable.Range(1, 25), positions.Select(row => row.Position));
        Assert.Equal(Enumerable.Range(1, 25), positions.Select(row => row.ActualPosition));
        CheckList(one, query, column, tile, null, false);
        Assert.All(positions, row =>
        {
            CheckList(row.Full, query, column, tile, row.Position, false);
            Assert.True(
                row.Growth <= limit && row.GrowthFromNative <= fromNativeLimit,
                $"{target} {query} {location} at {row.Position}: growth {row.Growth}, from native {row.GrowthFromNative}, limits {limit}/{fromNativeLimit} {row.Full.Asked.Unit}.");
        });
    }

    // Test the same program with a change whose presence matters: the chest has both a kind and a
    // solid flag. The open chest has only the flag, so swapping the two queries cannot pass.
    [Theory]
    [MemberData(nameof(SweepGroups))]
    public void Full_list_controls_distinguish_hits_from_misses(string target, string query, string location)
    {
        var column = location == "inside" ? 18 : 25;
        List<(int? Position, string Tile)> cases = [(1, "probe"), (13, "probe"), (25, "probe")];
        if (location == "inside")
        {
            cases.AddRange([(null, "probe"), (13, "chest-open")]);
        }

        var controls = cases
            .Select(control => new
            {
                control.Position,
                control.Tile,
                ExpectedHit = location == "inside" && (control.Tile == "probe" || query == "aabb"),
                Full = MeasureList(target, query, column, control.Tile, control.Position),
            }).ToArray();
        Save($"controls-{target}-{query}-{location}", new { target, query, location, column, Count = controls.Length, controls });
        Assert.All(controls, control => CheckList(control.Full, query, column, control.Tile, control.Position, control.ExpectedHit));
    }

    // Give the existing chest a SetTile name in the build's copy only.
    private static void NameChest(string directory)
    {
        var path = Path.Combine(directory, "assets/tilesets/world.tsj");
        var tileset = JsonNode.Parse(File.ReadAllText(path))!;
        var chest = tileset["tiles"]!.AsArray().Single(tile =>
            tile!["properties"]?.AsArray().Any(property =>
                (string?)property!["name"] == "kind" && (string?)property["value"] == "Chest") == true);
        chest!["properties"]!.AsArray().Add(new JsonObject { ["name"] = "name", ["type"] = "string", ["value"] = "probe" });
        File.WriteAllText(path, tileset.ToJsonString());
    }

    private sealed record Entry(int Column, int Row, int Tile);

    private sealed record Arm(
        string Unit, long[] Cycles, FrameBudgetSafety Safety, int Overruns, IReadOnlyList<int> DisplayOffSteps,
        int[] Made, int[] Counts, Entry[] Entries, int[] Hits, [property: JsonIgnore] ulong[] Pictures)
    {
        public double Mean => Cycles.Average();
        public long Peak => Cycles.Max();
    }

    private sealed record Pair(Arm Asked, Arm Empty)
    {
        internal long Added => Asked.Cycles.Sum() - Empty.Cycles.Sum();
        public double Q => (double)Added / Asked.Cycles.Length;
    }

    private sealed record Comparison(int Position, int ActualPosition, Pair Full, double Growth, double GrowthFromNative);

    // Subtract step totals before dividing, avoiding rounded means at a budget boundary.
    private static Comparison Compare(int position, Pair full, Pair one, long nativeTotal) =>
        new(position, Array.FindIndex(full.Asked.Entries, entry => entry.Row == 16) + 1, full,
            (double)(full.Added - one.Added) / FullList.MeasuredSteps,
            (double)(full.Added - nativeTotal) / FullList.MeasuredSteps);

    // Only the query differs within each pair. The relevant cell is always written last. Moving the
    // other rows from below to above the box moves that cell through every slot in sorted order. The pad
    // moves them, so that every position plays the same ROM: the program writes on the steps that hold A,
    // which start once the camera has settled, and those that also hold B write above the box.
    private static Pair MeasureList(string target, string query, int column, string tile, int? position)
    {
        var changes = position is null ? 1 : 25;
        var rows = position is null ? "256" : "made == 24 ? 256 : (Input.IsDown(Button.B) ? 16 + (i16)(made % 12) * 16 : 288 + (i16)(made % 11) * 16)";
        var columns = position is null ? $"{column * 16}" : $"made == 24 ? {column * 16} : at";
        var script = position is null ? FullList : FullList with { Holds = [new(["a"], 10, null, 10, FullList.WarmupSteps - 1), new(["b"], 10, null, 10, 8 + position.Value)] };
        return new Pair(Run(query), Run("none"));

        Arm Run(string operation)
        {
            var source = Source(operation, changes, rows: rows, column: columns, tile: tile, when: position is null ? "" : " && Input.IsDown(Button.A)");
            var name = $"sweep_{operation}_{column}_{changes}_{tile}";
            var build = FrameBudgetBuilds.Program(name, source, target, World, tile == "probe" ? NameChest : null);
            List<int> made = [];
            List<int> counts = [];
            List<int> hits = [];
            Entry[] entries = [];
            var report = Observe(build, script, (step, read) =>
            {
                made.Add(read("game.made"));
                counts.Add(read("tile changes.Count"));
                if (step < FullList.WarmupSteps)
                {
                    return;
                }

                hits.Add(read("game.hit"));
                Assert.Equal(291, read("game.hero.x") + 256 * read("game.hero.x", 1));
                Assert.Equal(259, read("game.hero.y") + 256 * read("game.hero.y", 1));
                int Part(int offset) => read("tile changes.Entries", offset);
                var current = Enumerable.Range(0, changes)
                    .Select(index => new Entry(Part(index * 3), Part(index * 3 + 1), Part(index * 3 + 2))).ToArray();
                if (entries.Length > 0)
                {
                    Assert.Equal(entries, current);
                }

                entries = current;
            });

            return new Arm(report.Unit, [.. report.Steps.Select(step => step.Cycles)], report.Safety,
                report.Summary.Overruns, report.Summary.DisplayOffSteps, [.. made], [.. counts], entries, [.. hits],
                [.. report.Steps.Select(step => step.Picture)]);
        }
    }

    private static void CheckList(Pair pair, string query, int column, string tile, int? position, bool expectedHit)
    {
        // SetTile numbers names from zero in source order. This fixture names just one tile.
        var others = Enumerable.Range(0, position.HasValue ? 24 : 0)
            .Select(i => new Entry(i + 1, i + 1 < position ? 1 + i % 12 : 18 + i % 11, 0));
        var expected = others.Append(new Entry(column, 16, 0)).OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).ToArray();
        var hit = OverlapsTile(query, expected, tile);
        Assert.Equal(expectedHit, hit);
        Assert.All(new[] { pair.Empty, pair.Asked }, arm =>
        {
            Assert.Equal(0, arm.Safety.Resets);
            Assert.Equal(0, arm.Safety.UnsafeVideoWrites);
            Assert.Equal(0, arm.Overruns);
            Assert.Empty(arm.DisplayOffSteps);
            Assert.Equal(FullList.MeasuredSteps, arm.Cycles.Length);
            Assert.Equal(FullList.WarmupSteps + FullList.MeasuredSteps, arm.Counts.Length);
            Assert.Equal(arm.Made, arm.Counts);
            Assert.All(arm.Counts.Skip(FullList.WarmupSteps - 1), count => Assert.Equal(expected.Length, count));
            Assert.Equal(expected, arm.Entries);
        });
        Assert.Equal(Enumerable.Repeat(0, FullList.MeasuredSteps), pair.Empty.Hits);
        Assert.Equal(Enumerable.Repeat(hit ? 1 : 0, FullList.MeasuredSteps), pair.Asked.Hits);
        Assert.Equal(hit, !pair.Empty.Pictures.SequenceEqual(pair.Asked.Pictures));
        Assert.True(pair.Added > 0, "The query did no measured work.");
    }

    // Read the authored cells and the replacement by name, independently of the compiler's collision
    // tables. Intersect pixel rectangles directly, with no row search, change bounds or split.
    private static bool OverlapsTile(string query, Entry[] changes, string tile)
    {
        using var map = JsonDocument.Parse(File.ReadAllText(TestRepository.File(World[0])));
        using var tileset = JsonDocument.Parse(File.ReadAllText(TestRepository.File(World[1])));
        var root = map.RootElement;
        var width = root.GetProperty("width").GetInt32();
        var first = root.GetProperty("tilesets")[0].GetProperty("firstgid").GetInt32();
        var cells = root.GetProperty("layers").EnumerateArray().Single(layer => layer.GetProperty("type").GetString() == "tilelayer")
            .GetProperty("data").EnumerateArray().Select(cell => cell.GetInt32() - first).ToArray();
        var properties = tileset.RootElement.GetProperty("tiles").EnumerateArray()
            .Where(item => item.TryGetProperty("properties", out _))
            .ToDictionary(item => item.GetProperty("id").GetInt32(), item => item.GetProperty("properties").EnumerateArray()
                .ToDictionary(prop => prop.GetProperty("name").GetString()!, prop => prop.GetProperty("value").ToString()));
        var replacement = properties.Single(item => tile == "probe"
            ? item.Value.GetValueOrDefault("kind") == "Chest"
            : item.Value.GetValueOrDefault("name") == tile).Key;
        foreach (var cell in changes)
        {
            cells[cell.Row * width + cell.Column] = replacement;
        }

        var pad = query == "touch" ? 1 : 0;
        return Enumerable.Range(0, cells.Length).Any(index =>
        {
            var x = index % width * 16;
            var y = index / width * 16;
            return x < 307 + pad && x + 16 > 291 - pad && y < 275 + pad && y + 16 > 259 - pad
                && properties.TryGetValue(cells[index], out var props)
                && (query == "touch" ? props.ContainsKey("kind") : props.GetValueOrDefault("retrosharpCollision") == "Solid");
        });
    }
}
