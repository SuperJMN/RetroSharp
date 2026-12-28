namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.AI;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Compile-time, manifest, zero-overhead, and diagnostic tests for <c>sdk/RetroSharp.AI</c> and
/// <c>src/RetroSharp.Sdk.Plugins.AI</c> (#4213). Cross-target emulated runtime tests live in
/// <see cref="AIRuntimeTests"/>.
/// </summary>
[LongRunning]
public sealed class RetroSharpAIPluginTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-ai-");

    public void Dispose() => workspace.Delete(recursive: true);

    public static TheoryData<string> SupportedTargetIds => new(SupportedTargets.Ids.Except([SupportedTargets.MegaDrive.Id]));

    private const string FullFeatureProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        SceneAsset Town = Scene.Load("town.tmj");
        FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF");

        enum Dir
        {
            North = 0,
            East = 1,
            South = 2,
            West = 3
        }

        enum Spell
        {
            Heal = 1,
            Shield = 2
        }

        enum AIEvent
        {
            None = 0,
            HeroHurt = 1,
            HeroDied = 2
        }

        struct Pos
        {
            i16 x;
            i16 y;
        }

        struct Slime : IActor
        {
            Pos pos;
            u8 hp;
            Dir facing;

            pure bool IsActive() => hp > 0;
            pure i16 X() => pos.x;
            pure i16 Y() => pos.y;
            void Draw(i16 screenX, i16 screenY) { }
        }

        struct EmptyFoe : IActor
        {
        }

        pure bool IsActive(this EmptyFoe foe) => false;
        pure i16 X(this EmptyFoe foe) => 0;
        pure i16 Y(this EmptyFoe foe) => 0;
        void Draw(this EmptyFoe foe, i16 screenX, i16 screenY) { }

        union Foe(EmptyFoe, Slime) : IActor;

        union MixedTag(EmptyFoe, u8, Slime);

        struct Wrap<T>
        {
            T inner;
        }

        struct HeroState
        {
            Pos pos;
            u8 hp;
            Dir facing;
        }

        struct GameContext
        {
            u8 lastTx;
            i8 lastDelta;
            u16 lastTarget;
            i16 lastOffset;
            bool lastFlag;
            Spell lastSpell;
            u8 callCount;
            bool busy;
        }

        struct CompanionActions : IAIActor
        {
            void MoveTo(ref GameContext ctx, u8 tx, i8 delta, bool sprint)
            {
                ctx.lastTx = tx;
                ctx.lastDelta = delta;
                ctx.lastFlag = sprint;
                ctx.callCount = (u8)(ctx.callCount + 1);
            }

            static void Cast(ref GameContext ctx, Spell spell, u16 target, i16 offset)
            {
                ctx.lastSpell = spell;
                ctx.lastTarget = target;
                ctx.lastOffset = offset;
                ctx.callCount = (u8)(ctx.callCount + 1);
            }
        }

        struct DirectorActions : IAIActor
        {
        }

        void SetPhase(this DirectorActions self, ref GameContext ctx, u8 phase)
        {
            ctx.lastTx = phase;
            ctx.callCount = (u8)(ctx.callCount + 1);
        }

        static class WorldState
        {
            static HeroState hero;
            static ActorSlots<Foe, 3> foes;
            static MixedTag mixed;
            static Wrap<HeroState> wrapped;
            static GameContext ctx;
        }

        void Main()
        {
            Video.Init();
            Video.Present();
            AI.Expose("hero", WorldState.hero);
            AI.Expose("foes", WorldState.foes);
            AI.Expose("heroPos", WorldState.hero.pos);
            AI.Expose("mixed", WorldState.mixed);
            AI.Expose("wrappedHero", WorldState.wrapped.inner);
            AI.Describe("companion", "You are Pip, a helpful 8-bit companion.");
            AI.DescribeFile("director", "prompts/director.md");

            WorldState.hero.hp = 10;
            WorldState.hero.facing = Dir.East;
            Slime slime;
            slime.pos.x = 32;
            slime.pos.y = 48;
            slime.hp = 4;
            WorldState.foes.slots[0] = slime;
            AI.Emit(AIEvent.HeroHurt, 3, 1);

            while (true)
            {
                AI.Poll(ref WorldState.ctx, busy: WorldState.ctx.busy);
                Video.WaitVBlank();
            }
        }
        """;

    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Game_importing_RetroSharp_AI_compiles_with_deterministic_manifest_verified_against_symbols(string targetId)
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "manifest-" + targetId)).FullName;
        WriteMinimalAssets(dir);
        var target = SupportedTargets.Find(targetId)!;
        var firstRom = Path.Combine(dir, "ember" + target.RomExtension);
        var secondDir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "manifest2-" + targetId)).FullName;
        WriteMinimalAssets(secondDir);
        var secondRom = Path.Combine(secondDir, "ember" + target.RomExtension);
        var symPath = Path.Combine(dir, "ember.sym");

        var first = Build(targetId, FullFeatureProgram, firstRom, symPath, baseDirectory: dir);
        var second = Build(targetId, FullFeatureProgram, secondRom, symbolsPath: null, baseDirectory: secondDir);

        Assert.False(first.Failed, FormatFailure(first));
        Assert.False(second.Failed, FormatFailure(second));

        var expectedRomName = "ember" + target.RomExtension;
        var firstManifest = BundleManifestFile(firstRom);
        var secondManifest = BundleManifestFile(secondRom);
        Assert.True(File.Exists(firstManifest));
        Assert.True(File.Exists(secondManifest));

        var firstBytes = File.ReadAllBytes(firstManifest);
        Assert.False(firstBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal(firstBytes, File.ReadAllBytes(secondManifest));

        var sym = ParseSymbolFile(symPath);
        using var doc = JsonDocument.Parse(firstBytes);
        var root = doc.RootElement;

        Assert.Equal("1.0", root.GetProperty("schemaVersion").GetString());
        Assert.Equal(targetId, root.GetProperty("target").GetString());
        Assert.Equal(expectedRomName, root.GetProperty("romFileName").GetString());
        // The target's screen, which a host's view of it drawn from a map shows (#4464).
        Assert.Equal(
            targetId switch { "gb" or "gg" => (160, 144), "sms" => (256, 192), "nes" => (256, 240), _ => throw new InvalidOperationException(targetId) },
            (root.GetProperty("viewport").GetProperty("width").GetInt32(), root.GetProperty("viewport").GetProperty("height").GetInt32()));
        Assert.Equal("little", root.GetProperty("endianness").GetString());

        var regions = root.GetProperty("addressSpace").GetProperty("regions");
        Assert.True(regions.GetArrayLength() >= 1);
        var expectedRegion = targetId switch
        {
            "gb" => ("WRAM", 0xC000, 0x2000),
            "nes" => ("RAM", 0x0000, 0x0800),
            "sms" or "gg" => ("RAM", 0xC000, 0x2000),
            _ => throw new InvalidOperationException(targetId),
        };
        Assert.Equal(expectedRegion.Item1, regions[0].GetProperty("name").GetString());
        Assert.Equal(expectedRegion.Item2, regions[0].GetProperty("busStart").GetInt32());
        Assert.Equal(expectedRegion.Item3, regions[0].GetProperty("size").GetInt32());

        // Protocol: contiguous mailbox, non-zero deterministic buildId, no eventTail
        var protocol = root.GetProperty("protocol");
        Assert.Equal(0xA1, protocol.GetProperty("magic").GetInt32());
        Assert.Equal(1, protocol.GetProperty("protocolVersion").GetInt32());
        Assert.NotEqual(0, protocol.GetProperty("buildId").GetInt32());
        Assert.Equal(57, protocol.GetProperty("mailboxSize").GetInt32());
        Assert.Equal(180, protocol.GetProperty("heartbeatTimeoutFrames").GetInt32());

        var fields = protocol.GetProperty("fields");
        Assert.False(fields.TryGetProperty("eventTail", out _));
        var mailboxAddress = protocol.GetProperty("mailboxAddress").GetUInt16();
        Assert.Equal(mailboxAddress, fields.GetProperty("magic").GetUInt16());
        Assert.Equal(8, fields.GetProperty("eventCapacity").GetInt32());
        Assert.Equal(3, fields.GetProperty("eventStride").GetInt32());
        Assert.Equal(16, fields.GetProperty("cmdArgsCapacity").GetInt32());

        // Every mailbox field address matches linked symbol table
        var mailboxPrefix = sym.Keys.Single(k => k.EndsWith("::mailbox.magic", StringComparison.Ordinal))[..^".magic".Length];
        Assert.Equal(sym[mailboxPrefix + ".magic"], fields.GetProperty("magic").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".protocolVersion"], fields.GetProperty("protocolVersion").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".buildId"], fields.GetProperty("buildId").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".tick"], fields.GetProperty("tick").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".connected"], fields.GetProperty("connected").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".busy"], fields.GetProperty("busy").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".appliedCmdSeq"], fields.GetProperty("appliedCmdSeq").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".cmdResult"], fields.GetProperty("cmdResult").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".hostHeartbeat"], fields.GetProperty("hostHeartbeat").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".cmdSeq"], fields.GetProperty("cmdSeq").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".cmdActionId"], fields.GetProperty("cmdActionId").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".cmdArgs[0]"], fields.GetProperty("cmdArgsBase").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".eventHead"], fields.GetProperty("eventHead").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".eventBuffer[0]"], fields.GetProperty("eventBuffer").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".hostGame"], fields.GetProperty("hostGame").GetUInt16());
        Assert.Equal(sym[mailboxPrefix + ".hostGameEvent"], fields.GetProperty("hostGameEvent").GetUInt16());

        // Resources: hero, foes (ActorSlots<Foe, 3> with fixed union), heroPos sub-path, mixed union with scalar case, wrapped generic sub-path
        var resources = root.GetProperty("resources").EnumerateArray().ToDictionary(e => e.GetProperty("name").GetString()!);
        Assert.Equal(new[] { "foes", "hero", "heroPos", "mixed", "wrappedHero" }, resources.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.All(resources.Values, r => Assert.True(r.GetProperty("readOnly").GetBoolean()));

        var heroFields = resources["hero"].GetProperty("storage").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal(sym["WorldState::hero.hp"], heroFields["hp"].GetProperty("storage").GetProperty("address").GetUInt16());
        var heroPosFields = resources["heroPos"].GetProperty("storage").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal(sym["WorldState::hero.pos.x"], heroPosFields["x"].GetProperty("storage").GetProperty("address").GetUInt16());
        Assert.Equal(sym["WorldState::hero.pos.y"], heroPosFields["y"].GetProperty("storage").GetProperty("address").GetUInt16());
        var facing = heroFields["facing"].GetProperty("storage");
        Assert.Equal(sym["WorldState::hero.facing"], facing.GetProperty("address").GetUInt16());
        Assert.Equal("u8", facing.GetProperty("wireType").GetString());
        Assert.Equal("East", facing.GetProperty("enumValues").GetProperty("1").GetString());

        // Generic wrapper sub-path resolves substituted type and preserves enum metadata
        var wrappedHeroFields = resources["wrappedHero"].GetProperty("storage").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal(sym["WorldState::wrapped.inner.facing"], wrappedHeroFields["facing"].GetProperty("storage").GetProperty("address").GetUInt16());
        Assert.Equal("u8", wrappedHeroFields["facing"].GetProperty("storage").GetProperty("wireType").GetString());
        Assert.Equal("South", wrappedHeroFields["facing"].GetProperty("storage").GetProperty("enumValues").GetProperty("2").GetString());

        // Union with a scalar case between struct cases still resolves enum metadata on later struct case
        var mixedCases = resources["mixed"].GetProperty("storage").GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal("u8", mixedCases[1].GetProperty("type").GetString());
        var mixedSlimeFields = mixedCases[2].GetProperty("storage").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal("u8", mixedSlimeFields["facing"].GetProperty("storage").GetProperty("wireType").GetString());
        Assert.Equal("West", mixedSlimeFields["facing"].GetProperty("storage").GetProperty("enumValues").GetProperty("3").GetString());

        var foesFields = resources["foes"].GetProperty("storage").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        var slots = foesFields["slots"].GetProperty("storage");
        Assert.Equal("array", slots.GetProperty("kind").GetString());
        Assert.Equal(3, slots.GetProperty("length").GetInt32());
        var foeUnion = slots.GetProperty("element");
        Assert.Equal("union", foeUnion.GetProperty("kind").GetString());
        var tagNode = foeUnion.GetProperty("tag");
        Assert.Equal(sym["WorldState::foes.slots[0].__rs_union_tag"], tagNode.GetProperty("address").GetUInt16());
        var tagStride = tagNode.GetProperty("stride").GetInt32();
        Assert.Equal(sym["WorldState::foes.slots[1].__rs_union_tag"], (ushort)(tagNode.GetProperty("address").GetUInt16() + tagStride));
        var slimeCase = foeUnion.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("type").GetString() == "Slime");
        var slimeFields = slimeCase.GetProperty("storage").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal(sym["WorldState::foes.slots[0].__rs_union_case_1_hp"], slimeFields["hp"].GetProperty("storage").GetProperty("address").GetUInt16());

        // Actors & tools
        var actors = root.GetProperty("actors").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!);
        Assert.Contains("CompanionActions", actors.Keys);
        Assert.Contains("DirectorActions", actors.Keys);
        var companionTools = actors["CompanionActions"].GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        Assert.Equal(new[] { "Cast", "MoveTo" }, companionTools.Keys.Order(StringComparer.Ordinal).ToArray());
        var castParams = companionTools["Cast"].GetProperty("parameters").EnumerateArray().ToArray();
        Assert.Equal(("spell", 0, 1), (castParams[0].GetProperty("name").GetString(), castParams[0].GetProperty("offset").GetInt32(), castParams[0].GetProperty("size").GetInt32()));
        Assert.Equal("Heal", castParams[0].GetProperty("enumValues").GetProperty("1").GetString());
        Assert.Equal(("target", 1, 2), (castParams[1].GetProperty("name").GetString(), castParams[1].GetProperty("offset").GetInt32(), castParams[1].GetProperty("size").GetInt32()));
        Assert.Equal(("offset", 3, 2), (castParams[2].GetProperty("name").GetString(), castParams[2].GetProperty("offset").GetInt32(), castParams[2].GetProperty("size").GetInt32()));

        // Events
        var events = root.GetProperty("events");
        Assert.Equal("None", events.GetProperty("0").GetString());
        Assert.Equal("HeroHurt", events.GetProperty("1").GetString());
        Assert.Equal("HeroDied", events.GetProperty("2").GetString());

        // Discovered SceneAsset & FontAsset metadata
        var assets = root.GetProperty("assets");
        var scene = Assert.Single(assets.GetProperty("scenes").EnumerateArray());
        Assert.Equal("Town", scene.GetProperty("name").GetString());
        Assert.Equal("town.tmj", scene.GetProperty("path").GetString());
        // The layer a host draws the scene from (#4464), in a game that keeps no world state.
        Assert.False(root.TryGetProperty("world", out _));
        Assert.Equal("scene", scene.GetProperty("tiles").GetProperty("layer").GetString());
        var font = Assert.Single(assets.GetProperty("fonts").EnumerateArray());
        Assert.Equal("Ui", font.GetProperty("name").GetString());
        Assert.Equal("font.png", font.GetProperty("path").GetString());
        Assert.Equal("0123456789ABCDEF", font.GetProperty("characters").GetString());

        // Prompts: inline vs file separation
        var prompts = root.GetProperty("prompts").EnumerateArray().ToDictionary(p => p.GetProperty("role").GetString()!);
        Assert.Equal("inline", prompts["companion"].GetProperty("kind").GetString());
        Assert.Equal("You are Pip, a helpful 8-bit companion.", prompts["companion"].GetProperty("text").GetString());
        Assert.Equal("file", prompts["director"].GetProperty("kind").GetString());
        Assert.Equal("prompts/director.md", prompts["director"].GetProperty("path").GetString());

        // UI metadata is omitted and no AIDialogue / AIBark storage is allocated when unused
        Assert.False(root.TryGetProperty("ui", out _));
        Assert.DoesNotContain(sym.Keys, key => key.Contains("__rs_ai_DialogueState", StringComparison.Ordinal));
        Assert.DoesNotContain(sym.Keys, key => key.Contains("__rs_ai_BarkState", StringComparison.Ordinal));
    }

    private const string DialogueAndBarkProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        struct GameCtx
        {
            u8 openTalk;
            u8 openProactive;
            u8 lastEvent;
        }

        static class S
        {
            static GameCtx ctx;
        }

        void Main()
        {
            Video.Init();
            Hud.Print(Ui, 1, 0, "HP");
            while (true)
            {
                Input.Poll();
                AI.Poll(ref S.ctx);
                AIBark.Update<1>(Ui);
                if (AIDialogue.IsOpen())
                {
                    S.ctx.lastEvent = (u8)AIDialogue.Update(Ui);
                }
                else if (S.ctx.openTalk != 0)
                {
                    S.ctx.openTalk = 0;
                    AIDialogue.Open(Ui, 1);
                }
                else if (S.ctx.openProactive != 0)
                {
                    S.ctx.openProactive = 0;
                    AIDialogue.OpenProactive(Ui);
                }

                Video.WaitVBlank();
            }
        }
        """;

    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void AIDialogue_and_AIBark_compile_with_target_width_and_manifest_ui_metadata_across_targets(string targetId)
    {
        var expectedCols = targetId switch
        {
            "gb" or "gg" => 18,
            "sms" => 29,
            "nes" => 30,
            _ => throw new InvalidOperationException(targetId),
        };
        var expectedDialogueMailboxSize = 14 + (8 * expectedCols);
        const int expectedBarkMaxChars = 60;
        var expectedBarkMailboxSize = 4 + expectedBarkMaxChars;
        var expectedOptionChars = expectedCols * 2;
        // Dialogue (14 + 8 * Cols mailbox + 11 + Cols state) + Bark (4 + 60 mailbox + 3 + Cols state).
        var maxUiRamBytes = targetId is "gb" or "gg" ? 280 : 400;

        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "ui-" + targetId)).FullName;
        WriteUiAssets(dir);
        var target = SupportedTargets.Find(targetId)!;
        var rom = Path.Combine(dir, "ember" + target.RomExtension);
        var symPath = Path.Combine(dir, "ember.sym");

        var result = Build(targetId, DialogueAndBarkProgram, rom, symPath, baseDirectory: dir);
        Assert.False(result.Failed, FormatFailure(result));
        // No clip (RS2011), sprite-flicker (RS2008), uncovered-print (RS2013), dynamic-coord or text-over-frames error.
        Assert.Empty(result.Diagnostics);

        var sym = ParseSymbolFile(symPath);
        var uiRamAddresses = sym
            .Where(entry => entry.Key.Contains("__rs_ai_DialogueState", StringComparison.Ordinal)
                || entry.Key.Contains("__rs_ai_BarkState", StringComparison.Ordinal))
            .Select(entry => entry.Value)
            .Distinct()
            .ToArray();
        // Dialogue mailbox (14 + 8 * Cols) + dialogue state (11 + Cols) + bark mailbox (4 + 60) + bark state (3 + Cols).
        Assert.True(
            uiRamAddresses.Length < maxUiRamBytes,
            $"Expected AIDialogue + AIBark RAM < {maxUiRamBytes} bytes on {targetId}, got {uiRamAddresses.Length}.");

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var root = doc.RootElement;
        var ui = root.GetProperty("ui");

        var dialogue = ui.GetProperty("dialogue");
        Assert.Equal(expectedDialogueMailboxSize, dialogue.GetProperty("mailboxSize").GetInt32());
        Assert.Equal(expectedCols, dialogue.GetProperty("cols").GetInt32());
        Assert.Equal(6, dialogue.GetProperty("rows").GetInt32());
        Assert.Equal(3, dialogue.GetProperty("maxOptions").GetInt32());
        Assert.Equal(expectedOptionChars, dialogue.GetProperty("optionChars").GetInt32());
        Assert.Equal("Ui", dialogue.GetProperty("font").GetString());
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ", dialogue.GetProperty("characters").GetString());

        var dlgPrefix = sym.Keys.Single(k => k.EndsWith("__rs_ai_DialogueState::mailbox.state", StringComparison.Ordinal))[..^".state".Length];
        var dlgFields = dialogue.GetProperty("fields");
        var dlgAddrs = sym.Where(e => e.Key.StartsWith(dlgPrefix + ".", StringComparison.Ordinal)).Select(e => e.Value).ToArray();
        Assert.True(dlgAddrs.Max() - dlgAddrs.Min() + 1 == dlgAddrs.Length, $"Expected contiguous dialogue mailbox on {targetId}.");
        Assert.Equal(sym[dlgPrefix + ".state"], dialogue.GetProperty("mailboxAddress").GetUInt16());

        Assert.Equal(sym[dlgPrefix + ".state"], dlgFields.GetProperty("state").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".reqSeq"], dlgFields.GetProperty("reqSeq").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".reqKind"], dlgFields.GetProperty("reqKind").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".reqArg"], dlgFields.GetProperty("reqArg").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".ackRespSeq"], dlgFields.GetProperty("ackRespSeq").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".ackProactiveSeq"], dlgFields.GetProperty("ackProactiveSeq").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".proactiveResult"], dlgFields.GetProperty("proactiveResult").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".respSeq"], dlgFields.GetProperty("respSeq").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".proactiveSeq"], dlgFields.GetProperty("proactiveSeq").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".viewKind"], dlgFields.GetProperty("viewKind").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".pageIndex"], dlgFields.GetProperty("pageIndex").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".pageCount"], dlgFields.GetProperty("pageCount").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".optionCount"], dlgFields.GetProperty("optionCount").GetUInt16());
        Assert.Equal(sym[dlgPrefix + ".saidOption"], dlgFields.GetProperty("saidOption").GetUInt16());
        var rowAddrs = dlgFields.GetProperty("rows").EnumerateArray().Select(e => e.GetUInt16()).ToArray();
        Assert.Equal(
            Enumerable.Range(0, 6).Select(row => sym[$"{dlgPrefix}.row{row}[0]"]).ToArray(),
            rowAddrs);
        Assert.Equal(
            new ushort[] { sym[dlgPrefix + ".said0[0]"], sym[dlgPrefix + ".said1[0]"] },
            dlgFields.GetProperty("said").EnumerateArray().Select(e => e.GetUInt16()).ToArray());

        var bark = ui.GetProperty("bark");
        Assert.Equal(expectedBarkMailboxSize, bark.GetProperty("mailboxSize").GetInt32());
        Assert.Equal(expectedCols, bark.GetProperty("cols").GetInt32());
        Assert.Equal(expectedBarkMaxChars, bark.GetProperty("maxChars").GetInt32());
        Assert.Equal(1, bark.GetProperty("hudRow").GetInt32());
        Assert.Equal("Ui", bark.GetProperty("font").GetString());
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:> ", bark.GetProperty("characters").GetString());

        var barkPrefix = sym.Keys.Single(k => k.EndsWith("__rs_ai_BarkState::mailbox.appliedBarkSeq", StringComparison.Ordinal))[..^".appliedBarkSeq".Length];
        var barkFields = bark.GetProperty("fields");
        var barkAddrs = sym.Where(e => e.Key.StartsWith(barkPrefix + ".", StringComparison.Ordinal)).Select(e => e.Value).ToArray();
        Assert.True(barkAddrs.Max() - barkAddrs.Min() + 1 == barkAddrs.Length, $"Expected contiguous bark mailbox on {targetId}.");
        Assert.Equal(sym[barkPrefix + ".appliedBarkSeq"], bark.GetProperty("mailboxAddress").GetUInt16());

        Assert.Equal(sym[barkPrefix + ".appliedBarkSeq"], barkFields.GetProperty("appliedBarkSeq").GetUInt16());
        Assert.Equal(sym[barkPrefix + ".barkFrames"], barkFields.GetProperty("barkFrames").GetUInt16());
        Assert.False(barkFields.TryGetProperty("covered", out _));
        Assert.Equal(sym[barkPrefix + ".barkSeq"], barkFields.GetProperty("barkSeq").GetUInt16());
        Assert.Equal(sym[barkPrefix + ".barkDuration"], barkFields.GetProperty("barkDuration").GetUInt16());
        Assert.Equal(sym[barkPrefix + ".barkText[0]"], barkFields.GetProperty("barkText").GetUInt16());

        // Verify the emitted game.ai.json parses cleanly through RetroSharp.AI.Host's bundle loader.
        var loaded = AIGameBundle.BesideRom(rom).Manifest;
        Assert.NotNull(loaded.Ui);
        var loadedDlg = Assert.IsType<AIDialogueUiManifest>(loaded.Ui!.Dialogue);
        Assert.Equal(expectedDialogueMailboxSize, loadedDlg.MailboxSize);
        Assert.Equal(expectedCols, loadedDlg.Cols);
        Assert.Equal(expectedOptionChars, loadedDlg.OptionChars);
        Assert.Equal(6, loadedDlg.Rows);
        Assert.Equal(3, loadedDlg.MaxOptions);
        Assert.Equal("Ui", loadedDlg.Font);
        Assert.Equal(sym[dlgPrefix + ".respSeq"], loadedDlg.Fields.RespSeq);
        Assert.Equal(rowAddrs, loadedDlg.Fields.Rows);
        Assert.Equal((byte)255, loadedDlg.RequestKinds.ViewSwapMenuArg);

        var loadedBark = Assert.IsType<AIBarkUiManifest>(loaded.Ui.Bark);
        Assert.Equal(expectedBarkMailboxSize, loadedBark.MailboxSize);
        Assert.Equal(expectedCols, loadedBark.Cols);
        Assert.Equal(expectedBarkMaxChars, loadedBark.MaxChars);
        Assert.Equal(1, loadedBark.HudRow);
        Assert.Equal("Ui", loadedBark.Font);
        Assert.Equal(sym[barkPrefix + ".barkText[0]"], loadedBark.Fields.BarkText);
    }

    [Fact]
    public void UI_font_characters_include_blank_space_without_duplicating_an_authored_space_glyph()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "ui-space-font")).FullName;
        WriteUiAssets(dir);
        // Replace '!' in Emberwick's 44-glyph strip with an authored space so the glyph count matches font.png.
        const string authoredWithSpace = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789., ?'-:>";
        var source = DialogueAndBarkProgram.Replace(
            "\"ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>\"",
            $"\"{authoredWithSpace}\"",
            StringComparison.Ordinal);

        var rom = Path.Combine(dir, "space-font.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);
        Assert.False(result.Failed, FormatFailure(result));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var ui = doc.RootElement.GetProperty("ui");
        Assert.Equal(authoredWithSpace, ui.GetProperty("dialogue").GetProperty("characters").GetString());
        Assert.Equal(authoredWithSpace, ui.GetProperty("bark").GetProperty("characters").GetString());
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void AIBark_under_scrolling_camera_on_SMS_and_GG_compiles_as_noop_without_bark_RAM_or_sprite_flicker(string targetId)
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "scroll-bark-" + targetId)).FullName;
        WriteUiAssets(dir);
        const string scrollingSource = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            SceneAsset Town = Scene.Load("town.tmj");
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            struct GameCtx { u8 x; }
            static class S { static GameCtx ctx; }

            void Main()
            {
                Video.Init();
                Hud.Print(Ui, 1, 0, "HP");
                while (true)
                {
                    AI.Poll(ref S.ctx);
                    AIBark.Update<1>(Ui);
                    S.ctx.x = (u8)(S.ctx.x + 1);
                    Camera.SetPosition(S.ctx.x, 0);
                    Camera.Apply();
                    Video.WaitVBlank();
                }
            }
            """;

        var target = SupportedTargets.Find(targetId)!;
        var rom = Path.Combine(dir, "scroll" + target.RomExtension);
        var symPath = Path.Combine(dir, "scroll.sym");
        var result = Build(targetId, scrollingSource, rom, symPath, baseDirectory: dir);

        Assert.False(result.Failed, FormatFailure(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("drawn with sprites", StringComparison.OrdinalIgnoreCase));

        var sym = ParseSymbolFile(symPath);
        Assert.DoesNotContain(sym.Keys, key => key.Contains("__rs_ai_BarkState", StringComparison.Ordinal));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        Assert.False(doc.RootElement.TryGetProperty("ui", out _));
    }

    // Under a camera that scrolls vertically the HUD is drawn with sprites, 8 a line. The dialogue's box covers the HUD's
    // rows (Scene.Cover(hud: true)) and prints its last row, 18 cells, at the HUD's row (#4284): the build proves those
    // prints, made inside the library's AIDialogue.Update, run only under that cover, where they write the page, so the
    // HUD's row keeps its 2 glyphs and the build does not warn that it flickers.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void AIDialogue_over_a_hud_of_sprites_leaves_the_huds_row_its_own_glyphs(string targetId)
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "scroll-dialogue-" + targetId)).FullName;
        var font = TestRepository.File("samples/shared/emberwick/assets/fonts/font.png").Replace("\\", "/", StringComparison.Ordinal);
        var source = $$"""
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            FontAsset Ui = Font.Asset("{{font}}", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            struct GameCtx { u8 y; u8 talk; }
            static class S { static GameCtx ctx; }

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/scrolling-hud.tmj");
                Hud.Print(Ui, 1, 0, "HP");
                while (true)
                {
                    Input.Poll();
                    AI.Poll(ref S.ctx);
                    if (AIDialogue.IsOpen()) { AIDialogue.Update(Ui); }
                    else if (S.ctx.talk != 0) { AIDialogue.Open(Ui, 1); }
                    S.ctx.y = (u8)(S.ctx.y + 1);
                    Camera.SetPosition(0, S.ctx.y);
                    Camera.Apply();
                    Video.WaitVBlank();
                }
            }
            """;

        var target = SupportedTargets.Find(targetId)!;
        var result = Build(targetId, source, Path.Combine(dir, "scroll" + target.RomExtension), symbolsPath: null, baseDirectory: TestRepository.Path("samples/scrolling-hud"));

        Assert.False(result.Failed, FormatFailure(result));
        Assert.DoesNotContain(result.Warnings, d => d.Code == Portable2DDiagnosticCodes.HudRowFlickers);
    }

    [Fact]
    public void BuildId_changes_when_UI_configuration_changes()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "ui-buildid")).FullName;
        WriteUiAssets(dir);

        int BuildAndReadId(string name, string source)
        {
            var rom = Path.Combine(dir, $"{name}.gb");
            var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);
            Assert.False(result.Failed, FormatFailure(result));
            using var doc = JsonDocument.Parse(File.ReadAllText(BundleManifestFile(rom)));
            return doc.RootElement.GetProperty("protocol").GetProperty("buildId").GetInt32();
        }

        var bothId = BuildAndReadId("both", DialogueAndBarkProgram);
        var row2Id = BuildAndReadId("row2", DialogueAndBarkProgram.Replace("AIBark.Update<1>(Ui);", "AIBark.Update<2>(Ui);", StringComparison.Ordinal));
        var noBarkId = BuildAndReadId("nobark", DialogueAndBarkProgram.Replace("AIBark.Update<1>(Ui);", "", StringComparison.Ordinal));

        Assert.NotEqual(bothId, row2Id);
        Assert.NotEqual(bothId, noBarkId);
    }

    [Fact]
    public void AIDialogue_and_AIBark_resolve_FontAsset_through_helper_parameters_with_multiple_fonts()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "ui-param-font")).FullName;
        WriteUiAssets(dir);
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");
            FontAsset Alt = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            void StepUI(FontAsset font)
            {
                AIBark.Update<1>(font);
                if (AIDialogue.IsOpen())
                {
                    AIDialogue.Update(font);
                }
                else
                {
                    AIDialogue.Open(font, 1);
                }
            }

            void Main()
            {
                Video.Init();
                Text.Print(Alt, 0, 0, "0");
                while (true)
                {
                    Input.Poll();
                    StepUI(Ui);
                    Video.WaitVBlank();
                }
            }
            """;

        var rom = Path.Combine(dir, "param-font.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);
        Assert.False(result.Failed, FormatFailure(result));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var ui = doc.RootElement.GetProperty("ui");
        Assert.Equal("Ui", ui.GetProperty("dialogue").GetProperty("font").GetString());
        Assert.Equal("Ui", ui.GetProperty("bark").GetProperty("font").GetString());
    }

    [Theory]
    [InlineData("dialogue-two-fonts", "single declared FontAsset", "Alt")]
    [InlineData("bark-two-fonts", "single declared FontAsset", "Alt")]
    [InlineData("bark-two-rows", "single HUD row", "AIBark.Update<2>(Ui)")]
    public void Invalid_AI_UI_configurations_produce_source_located_diagnostics(string kind, string expectedFragment, string expectedLocated)
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "uidiag-" + kind)).FullName;
        WriteUiAssets(dir);
        var source = kind switch
        {
            "dialogue-two-fonts" => """
                import RetroSharp.Portable2D;
                import RetroSharp.AI;
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");
                FontAsset Alt = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");
                void Main()
                {
                    Video.Init();
                    while (true)
                    {
                        Input.Poll();
                        AIDialogue.Open(Ui);
                        AIDialogue.Update(Alt);
                        Video.WaitVBlank();
                    }
                }
                """,
            "bark-two-fonts" => """
                import RetroSharp.Portable2D;
                import RetroSharp.AI;
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");
                FontAsset Alt = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");
                void Main()
                {
                    Video.Init();
                    while (true)
                    {
                        AIBark.Update<1>(Ui);
                        AIBark.Update<1>(Alt);
                        Video.WaitVBlank();
                    }
                }
                """,
            "bark-two-rows" => """
                import RetroSharp.Portable2D;
                import RetroSharp.AI;
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");
                void Main()
                {
                    Video.Init();
                    while (true)
                    {
                        AIBark.Update<1>(Ui);
                        AIBark.Update<2>(Ui);
                        Video.WaitVBlank();
                    }
                }
                """,
            _ => throw new InvalidOperationException(kind),
        };

        var rom = Path.Combine(dir, $"{kind}.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);

        Assert.True(result.Failed, $"Expected diagnostic for '{kind}'.");
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(RetroSharp.Core.DiagnosticCodes.PluginSourceError, diagnostic.Code);
        Assert.NotNull(diagnostic.Location.Document);
        var actualText = diagnostic.Location.Document!.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length);
        Assert.Equal(expectedLocated, actualText);
        Assert.Contains(expectedFragment, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    public async Task AI_host_loads_real_emitted_manifest_from_separate_output_dir_decodes_resources_and_dispatches_json_args(string targetId)
    {
        var srcDir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "host-src-" + targetId)).FullName;
        var outDir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "host-out-" + targetId)).FullName;
        WriteMinimalAssets(srcDir);
        var target = SupportedTargets.Find(targetId)!;
        var outRom = Path.Combine(outDir, "ember" + target.RomExtension);
        var symPath = Path.Combine(outDir, "ember.sym");

        var build = Build(targetId, FullFeatureProgram, outRom, symPath, baseDirectory: srcDir);
        Assert.False(build.Failed, FormatFailure(build));

        var bundle = AIGameBundle.BesideRom(outRom);
        var manifest = bundle.Manifest;
        Assert.Equal(targetId, manifest.Target);
        Assert.Equal("ember" + target.RomExtension, manifest.RomFileName);

        // Out-of-tree ROM output dir does not contain town.tmj; the bundle beside the ROM carries it.
        Assert.False(File.Exists(Path.Combine(outDir, "town.tmj")));
        var world = TiledWorldSummarizer.Summarize(manifest, bundle.Root);
        var town = Assert.Single(world.Scenes);
        Assert.Equal("Town", town.Name);
        Assert.Equal(20, town.WidthTiles);
        Assert.Equal(18, town.HeightTiles);

        // Populate RAM at the real linked symbol addresses and decode via AIGameSession.
        var sym = ParseSymbolFile(symPath);
        await using var ram = new InMemoryEmulatorTransport();
        ram.WriteByte(manifest.Protocol.Fields.Magic, manifest.Protocol.Magic);
        ram.WriteByte(manifest.Protocol.Fields.ProtocolVersion, manifest.Protocol.ProtocolVersion);
        ram.WriteUInt16(manifest.Protocol.Fields.BuildId, manifest.Protocol.BuildId);
        ram.WriteUInt16(manifest.Protocol.Fields.Tick, 5);
        ram.WriteByte(manifest.Protocol.Fields.Connected, 1);

        ram.WriteUInt16(sym["WorldState::hero.pos.x"], unchecked((ushort)(short)-12));
        ram.WriteUInt16(sym["WorldState::hero.pos.y"], 44);
        ram.WriteByte(sym["WorldState::hero.hp"], 9);
        ram.WriteByte(sym["WorldState::hero.facing"], 2); // Dir.South

        ram.WriteByte(sym["WorldState::foes.slots[0].__rs_union_tag"], 1); // Slime
        ram.WriteByte(sym["WorldState::foes.slots[0].__rs_union_case_1_hp"], 7);

        ram.WriteByte(sym["WorldState::mixed.__rs_union_tag"], 1); // scalar u8 case
        var mixedCase1 = manifest.FindResource("mixed")!.Storage.Cases.Single(c => c.Tag == 1).Storage;
        ram.WriteByte(mixedCase1.Address!.Value, 0xAB);

        await using var session = new AIGameSession(manifest, ram);
        await session.ConnectAsync();

        var state = await session.ReadStateAsync();
        var hero = Assert.IsType<AIStructValue>(state.Resources["hero"]);
        Assert.Equal(-12L, Assert.IsType<AIScalarValue>(Assert.IsType<AIStructValue>(hero.Fields["pos"]).Fields["x"]).RawValue);
        Assert.Equal("South", Assert.IsType<AIScalarValue>(hero.Fields["facing"]).EnumName);

        var foes = Assert.IsType<AIStructValue>(state.Resources["foes"]);
        var slot0 = Assert.IsType<AIUnionValue>(Assert.IsType<AIArrayValue>(foes.Fields["slots"]).Elements[0]);
        Assert.Equal("Slime", slot0.ActiveCaseType);
        Assert.Equal(7L, Assert.IsType<AIScalarValue>(Assert.IsType<AIStructValue>(slot0.Payload).Fields["hp"]).RawValue);

        var mixed = Assert.IsType<AIUnionValue>(state.Resources["mixed"]);
        Assert.Equal("u8", mixed.ActiveCaseType);
        Assert.Equal(0xABL, Assert.IsType<AIScalarValue>(mixed.Payload).RawValue);

        // Dispatch with JsonElement values (as RetroSharp.AI.Mcp hands over): enum string, bool, integers.
        using var castJson = JsonDocument.Parse("""{"spell":"Heal","target":4660,"offset":-2}""");
        var castArgs = castJson.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        ram.WriteByte(manifest.Protocol.Fields.CmdResult, manifest.Protocol.CmdResultCodes.Applied);
        ram.WriteByte(manifest.Protocol.Fields.AppliedCmdSeq, 1);
        var castResult = await session.ExecuteActionAsync("CompanionActions", "Cast", castArgs);
        Assert.Equal(AICommandStatus.Applied, castResult.Status);
        Assert.Equal(new byte[] { 1, 0x34, 0x12, 0xFE, 0xFF }, ram.ReadBytes(manifest.Protocol.Fields.CmdArgsBase, 5));

        using var moveJson = JsonDocument.Parse("""{"tx":7,"delta":-1,"sprint":true}""");
        var moveArgs = moveJson.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        ram.WriteByte(manifest.Protocol.Fields.AppliedCmdSeq, 2);
        var moveResult = await session.ExecuteActionAsync("CompanionActions", "MoveTo", moveArgs);
        Assert.Equal(AICommandStatus.Applied, moveResult.Status);
        Assert.Equal(new byte[] { 7, 0xFF, 1 }, ram.ReadBytes(manifest.Protocol.Fields.CmdArgsBase, 3));
    }

    [Fact]
    public void Generic_poll_helper_with_multiple_context_types_dispatches_all_matching_actors()
    {
        const string source = """
            import RetroSharp.AI;

            struct CtxA { u8 a; }
            struct CtxB { u8 b; }
            struct BotA : IAIActor { static void Ping(ref CtxA ctx, u8 v) { ctx.a = v; } }
            struct BotB : IAIActor { static void Pong(ref CtxB ctx, u8 v) { ctx.b = v; } }
            static class S { static CtxA a; static CtxB b; }

            void Step<T>(ref T context)
            {
                AI.Poll(ref context);
            }

            void Main()
            {
                Step(ref S.a);
                Step(ref S.b);
            }
            """;

        var rom = Path.Combine(workspace.FullName, "multi-ctx.gb");
        var result = Build("gb", source, rom, symbolsPath: null);
        Assert.False(result.Failed, FormatFailure(result));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var actors = doc.RootElement.GetProperty("actors").EnumerateArray()
            .ToDictionary(actor => actor.GetProperty("name").GetString()!);
        Assert.Equal(new[] { "BotA", "BotB" }, actors.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("CtxA", actors["BotA"].GetProperty("contextType").GetString());
        Assert.Equal("CtxB", actors["BotB"].GetProperty("contextType").GetString());
    }

    [Fact]
    public void Generic_union_cases_preserve_enum_wire_types_and_labels()
    {
        const string source = """
            import RetroSharp.AI;

            enum Dir { North = 0, East = 1, South = 2, West = 3 }
            enum Mood { Angry = -1, Calm = 0, Fierce = 300 }
            struct InnerA { Dir d; }
            struct InnerB { Mood m; }
            struct Box<T> { T value; u8 pad; }
            union Pick(Box<InnerA>, Box<InnerB>);
            struct Ctx { u8 v; }
            static class S { static Pick pick; static Ctx ctx; }

            void Main()
            {
                AI.Expose("pick", S.pick);
                AI.Poll(ref S.ctx);
            }
            """;

        var rom = Path.Combine(workspace.FullName, "generic-union.gb");
        var result = Build("gb", source, rom, symbolsPath: null);
        Assert.False(result.Failed, FormatFailure(result));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var pickStorage = Assert.Single(doc.RootElement.GetProperty("resources").EnumerateArray()).GetProperty("storage");
        var cases = pickStorage.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(2, cases.Length);

        var dirLeaf = cases[0].GetProperty("storage").GetProperty("fields")[0].GetProperty("storage")
            .GetProperty("fields")[0].GetProperty("storage");
        Assert.Equal("Dir", dirLeaf.GetProperty("type").GetString());
        Assert.Equal("u8", dirLeaf.GetProperty("wireType").GetString());
        Assert.Equal(1, dirLeaf.GetProperty("size").GetInt32());
        Assert.Equal("South", dirLeaf.GetProperty("enumValues").GetProperty("2").GetString());

        var moodLeaf = cases[1].GetProperty("storage").GetProperty("fields")[0].GetProperty("storage")
            .GetProperty("fields")[0].GetProperty("storage");
        Assert.Equal("Mood", moodLeaf.GetProperty("type").GetString());
        Assert.Equal("i16", moodLeaf.GetProperty("wireType").GetString());
        Assert.Equal(2, moodLeaf.GetProperty("size").GetInt32());
        Assert.Equal("Angry", moodLeaf.GetProperty("enumValues").GetProperty("-1").GetString());
        Assert.Equal("Fierce", moodLeaf.GetProperty("enumValues").GetProperty("300").GetString());
    }

    [Fact]
    public void BuildId_changes_when_exposed_aggregate_shape_changes()
    {
        const string baseSource = """
            import RetroSharp.AI;

            enum Dir { North = 1, South = 2 }
            struct InnerA { u8 code; }
            struct InnerB { u16 score; }
            struct Box<T> { T value; }
            struct Holder<T> { T item; Dir facing; u8 cells[4]; }
            union Pick(Box<InnerA>, Box<InnerB>);
            struct Ctx { u8 tick; }

            static class State
            {
                static Holder<InnerA> holder;
                static Pick pick;
                static Ctx ctx;
            }

            void Main()
            {
                AI.Expose("holder", State.holder);
                AI.Expose("item", State.holder.item);
                AI.Expose("pick", State.pick);
                State.holder.facing = Dir.North;
                AI.Poll(ref State.ctx);
            }
            """;

        int BuildAndReadId(string name, string source)
        {
            var rom = Path.Combine(workspace.FullName, $"{name}.gb");
            var result = Build("gb", source, rom, symbolsPath: null);
            Assert.False(result.Failed, FormatFailure(result));
            using var doc = JsonDocument.Parse(File.ReadAllText(BundleManifestFile(rom)));
            return doc.RootElement.GetProperty("protocol").GetProperty("buildId").GetInt32();
        }

        var baseline = BuildAndReadId("buildid-base", baseSource);
        var swappedFields = BuildAndReadId(
            "buildid-swap",
            baseSource.Replace("struct Holder<T> { T item; Dir facing; u8 cells[4]; }", "struct Holder<T> { Dir facing; T item; u8 cells[4]; }", StringComparison.Ordinal));
        var resizedArray = BuildAndReadId(
            "buildid-array",
            baseSource.Replace("u8 cells[4];", "u8 cells[8];", StringComparison.Ordinal));
        var swappedUnion = BuildAndReadId(
            "buildid-union",
            baseSource.Replace("union Pick(Box<InnerA>, Box<InnerB>);", "union Pick(Box<InnerB>, Box<InnerA>);", StringComparison.Ordinal));
        var widenedSubPath = BuildAndReadId(
            "buildid-subpath",
            baseSource.Replace("struct InnerA { u8 code; }", "struct InnerA { u16 code; }", StringComparison.Ordinal));

        Assert.NotEqual(baseline, swappedFields);
        Assert.NotEqual(baseline, resizedArray);
        Assert.NotEqual(baseline, swappedUnion);
        Assert.NotEqual(baseline, widenedSubPath);
    }

    [Fact]
    public void AI_Expose_adds_zero_RAM_and_zero_ROM_code_overhead()
    {
        const string withoutExpose = """
            import RetroSharp.AI;

            struct Stats { u8 hp; u16 xp; }
            struct Ctx { u8 dummy; }
            static class S { static Stats stats; static Ctx ctx; }

            void Main()
            {
                S.stats.hp = 9;
                S.stats.xp = 120;
                AI.Poll(ref S.ctx);
            }
            """;

        var withExpose = withoutExpose.Replace("S.stats.hp = 9;", "AI.Expose(\"stats\", S.stats);\n    S.stats.hp = 9;", StringComparison.Ordinal);

        var romA = Path.Combine(workspace.FullName, "no-expose.gb");
        var symA = Path.Combine(workspace.FullName, "no-expose.sym");
        var romB = Path.Combine(workspace.FullName, "with-expose.gb");
        var symB = Path.Combine(workspace.FullName, "with-expose.sym");

        var resA = Build("gb", withoutExpose, romA, symA);
        var resB = Build("gb", withExpose, romB, symB);
        Assert.False(resA.Failed, FormatFailure(resA));
        Assert.False(resB.Failed, FormatFailure(resB));

        // Exact same RAM addresses allocated (zero extra RAM from AI.Expose)
        var symbolsA = ParseSymbolFile(symA);
        var symbolsB = ParseSymbolFile(symB);
        Assert.Equal(symbolsA.Count, symbolsB.Count);
        Assert.Equal(symbolsA.Values.Order().ToArray(), symbolsB.Values.Order().ToArray());
        Assert.Equal(symbolsA["S::stats.hp"], symbolsB["S::stats.hp"]);
        Assert.Equal(symbolsA["S::stats.xp"], symbolsB["S::stats.xp"]);
        Assert.Equal(symbolsA["S::ctx.dummy"], symbolsB["S::ctx.dummy"]);
        // Exact same ROM bytes except the 2-byte buildId immediate (and 2-byte Game Boy global checksum)
        var bytesA = File.ReadAllBytes(romA);
        var bytesB = File.ReadAllBytes(romB);
        Assert.Equal(bytesA.Length, bytesB.Length);
        var diffBytes = Enumerable.Range(0, bytesA.Length).Count(i => bytesA[i] != bytesB[i]);
        Assert.InRange(diffBytes, 1, 5);
    }

    // The manifest names the events of the enum whose values AI.Emit takes, whatever the game names it and through a
    // helper's parameter too; an enum named AIEvent that no AI.Emit takes is not the game's event enum (#4239).
    [Fact]
    public void Events_come_from_the_enum_AI_Emit_takes_not_from_an_enum_named_AIEvent()
    {
        const string source = """
            import RetroSharp.AI;
            enum AIEvent { Unrelated = 0 }
            enum Signal { Started = 3, Won = 9 }
            void Raise(Signal signal) { AI.Emit(signal, 1); }
            void Main()
            {
                Raise(Signal.Won);
                AI.Emit(7);
            }
            """;

        var rom = Path.Combine(workspace.FullName, "signal.gb");
        var result = Build("gb", source, rom, symbolsPath: null);
        Assert.False(result.Failed, FormatFailure(result));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var events = doc.RootElement.GetProperty("events").EnumerateObject().Select(entry => (entry.Name, entry.Value.GetString())).ToList();
        Assert.Equal([("3", "Started"), ("9", "Won")], events);
    }

    // The manifest marks the events that reach AI.EmitNewGame, through a helper's parameter too, whatever their names, each
    // as the u8 the call writes; a member named NewGame that only plain AI.Emit takes is not marked (#4235).
    [Fact]
    public void New_game_events_are_those_AI_EmitNewGame_takes_not_a_member_named_NewGame()
    {
        const string source = """
            import RetroSharp.AI;
            enum Signal { NewGame = 1, Restart = 4, StartOver = 6 }
            const u8 Base = 250;
            void Begin(Signal signal) { AI.EmitNewGame(signal); }
            void Main()
            {
                AI.Emit(Signal.NewGame);
                AI.EmitNewGame(Base + 15);
                Begin(Signal.Restart);
                AI.EmitNewGame(Signal.StartOver, 2, 3);
            }
            """;

        var rom = Path.Combine(workspace.FullName, "newgame.gb");
        var result = Build("gb", source, rom, symbolsPath: null);
        Assert.False(result.Failed, FormatFailure(result));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(BundleManifestFile(rom)));
        var marked = doc.RootElement.GetProperty("newGameEvents").EnumerateArray().Select(id => id.GetString()).ToList();
        Assert.Equal(["4", "6", "9"], marked);
        var manifest = AIGameBundle.BesideRom(rom).Manifest;
        Assert.Equal(new byte[] { 4, 6, 9 }, manifest.NewGameEvents.Order());

        // Emitting StartOver through plain AI.Emit instead unmarks it and changes the build id.
        var plainRom = Path.Combine(workspace.FullName, "newgame-plain.gb");
        var plain = Build("gb", source.Replace("AI.EmitNewGame(Signal.StartOver", "AI.Emit(Signal.StartOver", StringComparison.Ordinal), plainRom, symbolsPath: null);
        Assert.False(plain.Failed, FormatFailure(plain));
        var plainManifest = AIGameBundle.BesideRom(plainRom).Manifest;
        Assert.Equal(new byte[] { 4, 9 }, plainManifest.NewGameEvents.Order());
        Assert.NotEqual(manifest.Protocol.BuildId, plainManifest.Protocol.BuildId);
    }

    // AI.ExposePlayer and AI.ExposeCompanion tell the host where the player and the companion are, from fields the game
    // never reads elsewhere, with no RAM of their own; the buildId covers them. A room is a SceneAsset field: the manifest
    // gives each scene the value such a field holds when it names it, so the host knows the map of the room.
    [Fact]
    public void AI_ExposePlayer_and_AI_ExposeCompanion_give_the_host_their_positions_and_rooms()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "perception")).FullName;
        WriteMinimalAssets(dir);
        File.Copy(Path.Combine(dir, "town.tmj"), Path.Combine(dir, "cave.tmj"));
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF");
            SceneAsset Cave = Scene.Load("cave.tmj");
            SceneAsset Town = Scene.Load("town.tmj");
            struct Body { i16 x; i16 y; u8 hp; }
            struct Hero { Body body; SceneAsset scene; }
            struct Pal { u8 x; u8 y; SceneAsset scene; }
            static class S { static Hero hero; static Pal pal; }
            void Main()
            {
                AI.Expose("hero", S.hero);
                AI.ExposePlayer(S.hero.body.x, S.hero.body.y, S.hero.scene);
                AI.ExposeCompanion(S.pal.x, S.pal.y, S.pal.scene);
                S.hero.scene = Town;
                S.pal.scene = S.hero.scene;
                if (S.pal.scene == Cave) { S.pal.x = 1; }
            }
            """;

        var rom = Path.Combine(dir, "perception.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);
        Assert.False(result.Failed, FormatFailure(result));
        var manifest = AIGameBundle.BesideRom(rom).Manifest;

        var player = manifest.Perception!.Player;
        var companion = manifest.Perception.Companion!;
        Assert.Equal(("i16", "i16", "u8"), (player.X.WireType, player.Y.WireType, player.Room.WireType));
        var hero = manifest.FindResource("hero")!.Storage;
        var body = hero.Fields.Single(field => field.Name == "body").Storage;
        Assert.Equal(body.Fields.Single(field => field.Name == "x").Storage.Address, player.X.Address);
        Assert.Equal(body.Fields.Single(field => field.Name == "y").Storage.Address, player.Y.Address);
        Assert.Equal(hero.Fields.Single(field => field.Name == "scene").Storage.Address, player.Room.Address);
        Assert.Equal(("u8", "u8", "u8"), (companion.X.WireType, companion.Y.WireType, companion.Room.WireType));
        Assert.Equal([("Cave", 0), ("Town", 1)], manifest.Assets.Scenes.Select(scene => (scene.Name, scene.Value)));

        var aloneRom = Path.Combine(dir, "perception-alone.gb");
        var alone = Build("gb", source.Replace("AI.ExposeCompanion(S.pal.x, S.pal.y, S.pal.scene);", "", StringComparison.Ordinal), aloneRom, symbolsPath: null, baseDirectory: dir);
        Assert.False(alone.Failed, FormatFailure(alone));
        var aloneManifest = AIGameBundle.BesideRom(aloneRom).Manifest;
        Assert.Null(aloneManifest.Perception!.Companion);
        Assert.NotEqual(manifest.Protocol.BuildId, aloneManifest.Protocol.BuildId);
        Assert.Null(player.Facing);
    }

    // A scene a statement loads is a resource of the analyzers' view (#4946), but no SceneAsset field can name it, so the
    // manifest, which gives each scene the value such a field holds, leaves it out.
    [Fact]
    public void The_scene_a_statement_loads_is_no_scene_of_the_manifest()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "statement-scene")).FullName;
        WriteMinimalAssets(dir);
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct Body { i16 x; i16 y; }
            struct Hero { Body body; }
            static class S { static Hero hero; }
            void Main()
            {
                Video.Init();
                Scene.Load("town.tmj");
                AI.Expose("hero", S.hero);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        var rom = Path.Combine(dir, "statement-scene.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);

        Assert.False(result.Failed, FormatFailure(result));
        Assert.Empty(AIGameBundle.BesideRom(rom).Manifest.Assets.Scenes);
    }

    // AI.ExposePlayerFacing, a field of the game's own enum naming Up, Down, Left and Right and the body's size, tells the
    // host which way the player faces and where his body's centre is; the buildId covers them.
    [Fact]
    public void AI_ExposePlayerFacing_gives_the_host_the_facing_and_the_body_size()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "facing")).FullName;
        WriteMinimalAssets(dir);
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF");
            SceneAsset Town = Scene.Load("town.tmj");
            enum Facing { Right = 1, Left, None, Down, Up }
            struct Hero { i16 x; i16 y; SceneAsset scene; Facing facing; }
            static class S { static Hero hero; }
            void Main()
            {
                AI.Expose("hero", S.hero);
                AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.scene);
                AI.ExposePlayerFacing(S.hero.facing, 16, 24);
                S.hero.scene = Town;
                S.hero.facing = Facing.Left;
            }
            """;

        var rom = Path.Combine(dir, "facing.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: dir);
        Assert.False(result.Failed, FormatFailure(result));
        var manifest = AIGameBundle.BesideRom(rom).Manifest;

        var facing = manifest.Perception!.Player.Facing!;
        var hero = manifest.FindResource("hero")!.Storage;
        Assert.Equal(hero.Fields.Single(field => field.Name == "facing").Storage.Address, facing.Storage.Address);
        Assert.Equal("Left", facing.Storage.EnumValues[2]);
        Assert.Equal((16, 24), (facing.Width, facing.Height));

        var plainRom = Path.Combine(dir, "facing-plain.gb");
        var plain = Build("gb", source.Replace("AI.ExposePlayerFacing(S.hero.facing, 16, 24);", "", StringComparison.Ordinal), plainRom, symbolsPath: null, baseDirectory: dir);
        Assert.False(plain.Failed, FormatFailure(plain));
        var plainManifest = AIGameBundle.BesideRom(plainRom).Manifest;
        Assert.NotEqual(manifest.Protocol.BuildId, plainManifest.Protocol.BuildId);
    }

    // An exposed resource's actors are placed with nothing more written (#4463): the manifest gives, for each type that
    // implements IActor, the fields its X(), Y() and IsActive() return, at the addresses the resource's storage has them,
    // with the union case it is; the buildId covers them. An actor that computes one of the three is exposed as before,
    // not placed, and the build says so where it is exposed.
    [Fact]
    public void An_exposed_actor_is_placed_by_the_fields_its_IActor_methods_return()
    {
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct Body { i16 x; i16 y; }
            interface IFoe : IActor { }
            struct Slime : IFoe
            {
                Body body; bool live;
                pure bool IsActive() => live;
                pure i16 X() => body.x;
                pure i16 Y() => body.y;
                void Draw(i16 screenX, i16 screenY) { }
            }
            struct Bat : IFoe
            {
                u8 tick; u8 x; u8 y; bool live;
                pure bool IsActive() { return live; }
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }
            union Foe(Slime, Bat) : IFoe;
            struct Chief : IActor
            {
                i16 left; i16 top; bool up;
                pure bool IsActive() => up;
                pure i16 X() => left;
                pure i16 Y() => top;
                void Draw(i16 screenX, i16 screenY) { }
            }
            struct Spark : IActor
            {
                i16 x; i16 y; u8 kind;
                pure bool IsActive() => kind != 0;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }
            struct Mark { i16 x; i16 y; bool live; }
            struct World { ActorSlots<Foe, 3> foes; Chief chief; ActorSlots<Spark, 2> sparks; Mark mark; }
            static class S { static World world; }
            void Main()
            {
                AI.Expose("foes", S.world.foes);
                AI.Expose("world", S.world);
                S.world.foes.Draw(0, 0);
                S.world.sparks.Draw(0, 0);
                S.world.chief.Draw(0, 0);
                S.world.mark.live = true;
            }
            """;

        var rom = Path.Combine(workspace.FullName, "placed.gb");
        var result = Build("gb", source, rom, symbolsPath: null);
        Assert.False(result.Failed, FormatFailure(result));
        var manifest = AIGameBundle.BesideRom(rom).Manifest;

        var placed = manifest.Placed!;
        Assert.Equal(
            ["foes Slime", "foes Bat", "world Slime", "world Bat", "world Chief"],
            placed.Select(actor => $"{actor.Resource} {actor.Name}"));
        var slots = manifest.FindResource("foes")!.Storage.Fields.Single(field => field.Name == "slots").Storage.Element!;
        AIStorageNode Field(AIStorageNode node, params string[] path) =>
            path.Aggregate(node, (at, name) => at.Fields.Single(field => field.Name == name).Storage);
        var (slime, bat) = (placed[0], placed[1]);
        Assert.Equal(
            (Field(slots.Cases[0].Storage, "body", "x").Address, Field(slots.Cases[0].Storage, "body", "y").Address, Field(slots.Cases[0].Storage, "live").Address),
            (slime.X.Address, slime.Y.Address, slime.Active.Address));
        Assert.Equal(
            (Field(slots.Cases[1].Storage, "x").Address, Field(slots.Cases[1].Storage, "y").Address, Field(slots.Cases[1].Storage, "live").Address),
            (bat.X.Address, bat.Y.Address, bat.Active.Address));
        Assert.Equal(3, new[] { slime.X.Address, slime.Y.Address, slime.Active.Address }.Distinct().Count());
        Assert.Equal(slots.Stride, slime.Active.Stride);
        Assert.Equal((3, "i16", "u8", "bool"), (slime.X.Length!.Value, slime.X.WireType, bat.X.WireType, bat.Active.WireType));
        Assert.Equal(
            [(slots.Tag!.Address, 0L), (slots.Tag.Address, 1L)],
            new[] { slime, bat }.Select(actor => { var when = Assert.Single(actor.When); return (when.Tag.Address, when.Value); }));
        // The same storage reached from the resource that holds it, and an actor outside an array: no length, no case.
        var world = manifest.FindResource("world")!.Storage;
        Assert.Equal((slime.X.Address, bat.Active.Address), (placed[2].X.Address, placed[3].Active.Address));
        var chief = placed[4];
        Assert.Equal(
            (Field(world, "chief", "left").Address, Field(world, "chief", "top").Address, Field(world, "chief", "up").Address, (int?)null, 0),
            (chief.X.Address, chief.Y.Address, chief.Active.Address, chief.X.Length, chief.When.Count));
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(
            "AI.Expose exposes the fields of Spark, but a look's caption cannot say where one stands: its IsActive() does not return a bool field of its own. Return the field that holds it, for the caption to name a Spark at its place.",
            warning.Message);
        Assert.Equal("S.world", warning.Location.Document!.Text.Substring(warning.Location.Start, warning.Location.Length));
        Assert.Equal(source.LastIndexOf("S.world);", StringComparison.Ordinal), warning.Location.Start);

        // The buildId tells apart the manifest of the same storage with an actor not placed.
        var plainRom = Path.Combine(workspace.FullName, "placed-plain.gb");
        var plain = Build("gb", source.Replace("pure i16 X() => left;", "pure i16 X() => left + 1;", StringComparison.Ordinal), plainRom, symbolsPath: null);
        Assert.False(plain.Failed, FormatFailure(plain));
        var plainManifest = AIGameBundle.BesideRom(plainRom).Manifest;
        Assert.Equal(["foes Slime", "foes Bat", "world Slime", "world Bat"], plainManifest.Placed!.Select(actor => $"{actor.Resource} {actor.Name}"));
        Assert.NotEqual(manifest.Protocol.BuildId, plainManifest.Protocol.BuildId);
    }

    // The host reads fields: an actor is placed only when X(), Y() and IsActive() are each one return of a field of the
    // actor itself, which the language lets be a u8, an i8 or an i16 for a coordinate and a bool for IsActive (a u16
    // needs a cast, RS1144, and a number is no bool, RS1133). Any other body leaves the actor exposed and not placed,
    // with a warning that names the method: a value it computes, a field of something else, an array's element, and a
    // return that is not all the body does.
    [Theory]
    [InlineData("pure i16 Y() => y;", "pure i16 Y() => (i16)far;", "Y()")]
    [InlineData("pure i16 X() => x;", "pure i16 X() => Shared.at.x;", "X()")]
    [InlineData("pure i16 X() => x;", "pure i16 X() => marks[0];", "X()")]
    [InlineData("pure i16 X() => x;", "pure i16 X() { if (!live) { return 0; } return x; }", "X()")]
    [InlineData("pure bool IsActive() => live;", "pure bool IsActive() => marks[1] != 0;", "IsActive()")]
    public void An_actor_is_not_placed_when_a_method_returns_no_field_of_its_own(string written, string instead, string method)
    {
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct Spot { i16 x; }
            static class Shared { static Spot at; }
            struct Bat : IActor
            {
                i16 x; i16 y; bool live; u8 marks[2]; u16 far;
                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }
            static class S { static Bat bat; }
            void Main()
            {
                AI.Expose("bat", S.bat);
                S.bat.Draw(0, 0);
                Shared.at.x = 1;
            }
            """;
        var name = $"unplaced-{Math.Abs(instead.GetHashCode(StringComparison.Ordinal))}";

        var rom = Path.Combine(workspace.FullName, name + ".gb");
        var result = Build("gb", source.Replace(written, instead, StringComparison.Ordinal), rom, symbolsPath: null);

        Assert.False(result.Failed, FormatFailure(result));
        var manifest = AIGameBundle.BesideRom(rom).Manifest;
        Assert.Null(manifest.Placed);
        Assert.NotNull(manifest.FindResource("bat"));
        Assert.Contains($"a look's caption cannot say where one stands: its {method} does not return a", Assert.Single(result.Warnings).Message);
    }

    // The plugin walks an exposed type before the language refuses one that holds itself: the walk ends, and the build
    // reports the language's error.
    [Fact]
    public void An_exposed_type_that_holds_itself_is_reported_by_the_language()
    {
        const string source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct Node { u8 v; Node next; }
            static class S { static Node node; }
            void Main() { AI.Expose("node", S.node); S.node.v = 1; }
            """;

        var result = Build("gb", source, Path.Combine(workspace.FullName, "cycle.gb"), symbolsPath: null);

        Assert.True(result.Failed);
        Assert.Contains("RS1203", FormatFailure(result), StringComparison.Ordinal);
    }

    [Fact]
    public void AI_plugin_emits_no_sidecar_when_RetroSharp_AI_is_not_imported()
    {
        var rom = Path.Combine(workspace.FullName, "plain.gb");
        var result = Build("gb", "void Main() { }", rom, symbolsPath: null);
        Assert.False(result.Failed, FormatFailure(result));
        Assert.False(Directory.Exists(rom + AIPlugin.CatalogSuffix));
    }

    // #4437: the CLI's build of each ROM of a game writes beside it a catalog of that one game: the bundle named after the
    // ROM, holding game.ai.json and every file it names, its prompt, map and font, with the map's external tileset and its
    // image (#4464), in the layout the files keep under their deepest common directory, here above the project, which the
    // map's reference to its tileset and the tileset's to its image still find.
    [Fact]
    public void The_build_writes_beside_each_rom_a_catalog_holding_the_files_its_manifest_names_and_the_tilesets_of_its_maps()
    {
        var project = Directory.CreateDirectory(Path.Combine(workspace.FullName, "game")).FullName;
        var shared = Path.Combine(workspace.FullName, "shared");
        WriteMinimalAssets(project);
        Directory.CreateDirectory(Path.Combine(shared, "maps"));
        Directory.CreateDirectory(Path.Combine(shared, "tilesets"));
        File.Move(Path.Combine(project, "rooted.tmj"), Path.Combine(shared, "maps", "town.tmj"));
        File.WriteAllText(
            Path.Combine(shared, "maps", "town.tmj"),
            File.ReadAllText(Path.Combine(shared, "maps", "town.tmj")).Replace(Path.Combine(project, "tiles.tsj"), "../tilesets/tiles.tsj", StringComparison.Ordinal));
        File.Move(Path.Combine(project, "tiles.tsj"), Path.Combine(shared, "tilesets", "tiles.tsj"));
        File.Copy(Path.Combine(project, "tiles.png"), Path.Combine(shared, "tilesets", "tiles.png"));
        File.WriteAllText(Path.Combine(project, "main.rcs"), """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            SceneAsset Town = Scene.Load("../shared/maps/town.tmj");
            FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF");

            void Main()
            {
                AI.DescribeFile("director", "prompts/director.md");
            }
            """);
        File.WriteAllText(Path.Combine(project, "game.retrosharp.json"), """
            { "targets": ["gb", "sms"], "sources": ["main.rcs"], "libraries": ["RetroSharp.Portable2D", "RetroSharp.AI"] }
            """);
        var plugin = SdkPluginPackageFixture.StageFromProject(Path.Combine(workspace.FullName, "plugins"), "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj");
        var log = new StringWriter();

        var exit = CliRunner.Run(
            ["--lib-path", TestRepository.Directory("sdk/RetroSharp.AI"), "--sdk-plugin-path", plugin, Path.Combine(project, "game.retrosharp.json")],
            log,
            log);

        Assert.True(exit == 0, log.ToString());
        foreach (var rom in new[] { "game.gb", "game.sms" })
        {
            var bundle = AIGameBundle.BesideRom(Path.Combine(project, rom));
            Assert.Equal(rom, bundle.Manifest.RomFileName);
            Assert.Empty(Directory.GetFiles(project, rom + ".*.json"));
            Assert.Equal("shared/maps/town.tmj", Assert.Single(bundle.Manifest.Assets.Scenes).Path);
            Assert.Equal("game/font.png", Assert.Single(bundle.Manifest.Assets.Fonts).Path);
            Assert.Equal("game/prompts/director.md", Assert.Single(bundle.Manifest.Prompts).Path);
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(shared, "tilesets", "tiles.tsj")),
                File.ReadAllBytes(Path.Combine(bundle.Root, "shared", "tilesets", "tiles.tsj")));
            Assert.Equal(
                File.ReadAllText(Path.Combine(project, "prompts", "director.md")),
                File.ReadAllText(Path.Combine(bundle.Root, "game", "prompts", "director.md")));
            Assert.Equal(
                ["game.ai.json", "game/font.png", "game/prompts/director.md", "shared/maps/town.tmj", "shared/tilesets/tiles.png", "shared/tilesets/tiles.tsj"],
                Directory.GetFiles(bundle.Root, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(bundle.Root, file).Replace(Path.DirectorySeparatorChar, '/'))
                    .Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void AI_plugin_entry_point_and_package_manifest_are_coherent()
    {
        var descriptor = new AIPluginEntryPoint().CreateDescriptor();
        Assert.Equal(AIPlugin.PluginId, descriptor.Id);
        Assert.Equal(SdkPluginDescriptor.StaticCompilerAbi, descriptor.RequiredCompilerAbi);
        Assert.Single(descriptor.ProgramAnalyzers, analyzer => analyzer.Id == AIPlugin.AnalyzerId);

        using var pkg = JsonDocument.Parse(File.ReadAllBytes(TestRepository.File("src/RetroSharp.Sdk.Plugins.AI/retrosharp-package.json")));
        var root = pkg.RootElement;
        Assert.Equal(AIPlugin.PluginId, root.GetProperty("packageId").GetString());
        Assert.Equal("sdk-plugin", root.GetProperty("kind").GetString());
        Assert.Equal(typeof(AIPluginEntryPoint).FullName, root.GetProperty("plugin").GetProperty("entryPoint").GetString());
    }

    [Theory]
    [InlineData("rvalue", "static field", "MakeStats()")]
    [InlineData("local", "local variable", "local")]
    [InlineData("parameter", "parameter", "param")]
    [InlineData("indexed", "indexed", "S.bag.items[0]")]
    [InlineData("duplicate-expose", "already exposed", "\"hp\"")]
    [InlineData("empty-expose-name", "non-empty", "\"\"")]
    [InlineData("actor-non-void", "must return void", "Act")]
    [InlineData("actor-missing-ref", "ref", "Act")]
    [InlineData("actor-bad-param", "scalar or enum", "p")]
    [InlineData("actor-instance-field", "stateless", "state")]
    [InlineData("actor-generic", "Generic type", "Bad")]
    [InlineData("actor-union", "union", "Bad")]
    [InlineData("actor-too-many-bytes", "16 bytes", "Big")]
    [InlineData("actor-unpolled-context", "AI.Poll", "Act")]
    [InlineData("duplicate-describe", "already described", "\"companion\"")]
    [InlineData("empty-describe", "non-empty", "\"\"")]
    [InlineData("bad-event-value", "0..255", "TooBig")]
    [InlineData("two-event-enums", "one event enum", "Combat.Hit")]
    [InlineData("new-game-two-event-enums", "one event enum", "Combat.Hit")]
    [InlineData("new-game-runtime-value", "known when the game compiles", "next")]
    [InlineData("new-game-also-emitted", "only through AI.EmitNewGame", "AIEvent.NewGame")]
    [InlineData("perceived-aggregate", "scalar", "S.hero.body")]
    [InlineData("perceived-flag", "number", "S.hero.flag")]
    [InlineData("perceived-local", "local variable", "x")]
    [InlineData("perceived-wide-position", "number (u8, i8 or i16)", "S.hero.x")]
    [InlineData("perceived-handle-room", "static field", "Town")]
    [InlineData("player-twice", "once", "S.hero.x")]
    [InlineData("companion-alone", "AI.ExposePlayer", "S.hero.x")]
    [InlineData("facing-not-enum", "enum", "S.hero.dir")]
    [InlineData("facing-lacks-direction", "Up, Down, Left and Right", "S.hero.compass")]
    [InlineData("facing-stored-size", "constant", "S.hero.w")]
    [InlineData("facing-zero-size", "1..255", "0")]
    [InlineData("facing-alone", "AI.ExposePlayer", "S.hero.facing")]
    [InlineData("facing-twice", "once", "S.hero.facing")]
    [InlineData("describe-file-missing", "'lore.md', which does not exist", "\"lore.md\"")]
    [InlineData("tileset-rooted", "rooted path", "Rooted")]
    [InlineData("image-rooted", "names its image by the rooted path", "RootedArt")]
    public void Invalid_AI_declarations_produce_source_located_diagnostics(string kind, string expectedFragment, string expectedLocated)
    {
        var source = kind switch
        {
            "rvalue" => """
                import RetroSharp.AI;
                struct Stats { u8 hp; }
                Stats MakeStats() { Stats s; s.hp = 1; return s; }
                void Main() { AI.Expose("hp", MakeStats()); }
                """,
            "local" => """
                import RetroSharp.AI;
                struct Stats { u8 hp; }
                void Main() { Stats local; local.hp = 1; AI.Expose("local", local); }
                """,
            "parameter" => """
                import RetroSharp.AI;
                struct Stats { u8 hp; }
                void Helper(Stats param) { AI.Expose("p", param); }
                void Main() { Stats s; Helper(s); }
                """,
            "indexed" => """
                import RetroSharp.AI;
                struct Item { u8 id; }
                struct Bag { Item items[4]; }
                static class S { static Bag bag; }
                void Main() { AI.Expose("first", S.bag.items[0]); }
                """,
            "duplicate-expose" => """
                import RetroSharp.AI;
                struct Stats { u8 hp; }
                static class S { static Stats a; static Stats b; }
                void Main() { AI.Expose("hp", S.a); AI.Expose("hp", S.b); }
                """,
            "empty-expose-name" => """
                import RetroSharp.AI;
                struct Stats { u8 hp; }
                static class S { static Stats a; }
                void Main() { AI.Expose("", S.a); }
                """,
            "actor-non-void" => """
                import RetroSharp.AI;
                struct Ctx { u8 v; }
                struct Bad : IAIActor { u8 Act(ref Ctx ctx) { return 1; } }
                static class S { static Ctx ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "actor-missing-ref" => """
                import RetroSharp.AI;
                struct Ctx { u8 v; }
                struct Bad : IAIActor { void Act(Ctx ctx) { } }
                static class S { static Ctx ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "actor-bad-param" => """
                import RetroSharp.AI;
                struct Pair { u8 a; u8 b; }
                struct Ctx { u8 v; }
                struct Bad : IAIActor { void Act(ref Ctx ctx, Pair p) { } }
                static class S { static Ctx ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "actor-instance-field" => """
                import RetroSharp.AI;
                struct Ctx { u8 v; }
                struct Bad : IAIActor { u8 state; void Act(ref Ctx ctx) { } }
                static class S { static Ctx ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "actor-generic" => """
                import RetroSharp.AI;
                struct Ctx { u8 v; }
                struct Bad<T> : IAIActor { void Act(ref Ctx ctx) { } }
                static class S { static Ctx ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "actor-union" => """
                import RetroSharp.AI;
                struct A { u8 x; }
                struct B { u8 y; }
                union Bad(A, B) : IAIActor;
                void Main() { }
                """,
            "actor-too-many-bytes" => """
                import RetroSharp.AI;
                struct Ctx { u8 v; }
                struct Bad : IAIActor { void Big(ref Ctx ctx, u16 a, u16 b, u16 c, u16 d, u16 e, u16 f, u16 g, u16 h, u8 overflow) { } }
                static class S { static Ctx ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "actor-unpolled-context" => """
                import RetroSharp.AI;
                struct CtxA { u8 v; }
                struct CtxB { u8 v; }
                struct Bad : IAIActor { void Act(ref CtxA ctx) { } }
                static class S { static CtxB ctx; }
                void Main() { AI.Poll(ref S.ctx); }
                """,
            "describe-file-missing" => """
                import RetroSharp.AI;
                void Main() { AI.DescribeFile("lore", "lore.md"); }
                """,
            "tileset-rooted" => """
                import RetroSharp.Portable2D;
                import RetroSharp.AI;
                SceneAsset Rooted = Scene.Load("rooted.tmj");
                void Main() { }
                """,
            "image-rooted" => """
                import RetroSharp.Portable2D;
                import RetroSharp.AI;
                SceneAsset RootedArt = Scene.Load("image-rooted.tmj");
                void Main() { }
                """,
            "duplicate-describe" => """
                import RetroSharp.AI;
                void Main()
                {
                    AI.Describe("companion", "Hello");
                    AI.DescribeFile("companion", "companion.md");
                }
                """,
            "empty-describe" => """
                import RetroSharp.AI;
                void Main() { AI.Describe("companion", ""); }
                """,
            "bad-event-value" => """
                import RetroSharp.AI;
                enum AIEvent { None = 0, TooBig = 300 }
                void Main() { AI.Emit(AIEvent.None); }
                """,
            "two-event-enums" => """
                import RetroSharp.AI;
                enum Quest { Started = 0 }
                enum Combat { Hit = 0 }
                void Main() { AI.Emit(arg0: 1, eventId: Quest.Started); AI.Emit(Combat.Hit); }
                """,
            "new-game-two-event-enums" => """
                import RetroSharp.AI;
                enum Quest { Started = 0 }
                enum Combat { Hit = 1 }
                void Main() { AI.Emit(Quest.Started); AI.EmitNewGame(Combat.Hit); }
                """,
            "new-game-runtime-value" => """
                import RetroSharp.AI;
                enum AIEvent { NewGame = 1, StartOver = 2 }
                void Main()
                {
                    AIEvent next = AIEvent.NewGame;
                    if (AI.IsConnected()) { next = AIEvent.StartOver; }
                    AI.EmitNewGame(next);
                }
                """,
            "new-game-also-emitted" => """
                import RetroSharp.AI;
                enum AIEvent { NewGame = 1 }
                void Main() { AI.EmitNewGame(AIEvent.NewGame); AI.Emit(AIEvent.NewGame); }
                """,
            "perceived-aggregate" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Body { i16 x; i16 y; }
                struct Hero { Body body; SceneAsset room; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.body, S.hero.body, S.hero.room); }
                """,
            "perceived-flag" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { i16 y; bool flag; SceneAsset room; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.flag, S.hero.y, S.hero.room); }
                """,
            "perceived-local" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { i16 y; SceneAsset room; }
                static class S { static Hero hero; }
                void Main() { i16 x = 3; AI.ExposePlayer(x, S.hero.y, S.hero.room); }
                """,
            "perceived-wide-position" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { u16 x; i16 y; SceneAsset room; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); }
                """,
            "perceived-handle-room" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { i16 x; i16 y; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, Town); }
                """,
            "player-twice" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { i16 x; i16 y; SceneAsset room; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.y, S.hero.y, S.hero.room); AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); }
                """,
            "companion-alone" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { i16 x; i16 y; SceneAsset room; }
                static class S { static Hero hero; }
                void Main() { AI.ExposeCompanion(S.hero.x, S.hero.y, S.hero.room); }
                """,
            "facing-not-enum" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                struct Hero { i16 x; i16 y; SceneAsset room; u8 dir; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); AI.ExposePlayerFacing(S.hero.dir, 16, 16); }
                """,
            "facing-lacks-direction" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                enum Compass { North, South, East, West }
                struct Hero { i16 x; i16 y; SceneAsset room; Compass compass; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); AI.ExposePlayerFacing(S.hero.compass, 16, 16); }
                """,
            "facing-stored-size" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                enum Facing { Up, Down, Left, Right }
                struct Hero { i16 x; i16 y; SceneAsset room; Facing facing; u8 w; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); AI.ExposePlayerFacing(S.hero.facing, S.hero.w, 16); }
                """,
            "facing-zero-size" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                enum Facing { Up, Down, Left, Right }
                struct Hero { i16 x; i16 y; SceneAsset room; Facing facing; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); AI.ExposePlayerFacing(S.hero.facing, 16, 0); }
                """,
            "facing-alone" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                enum Facing { Up, Down, Left, Right }
                struct Hero { Facing facing; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayerFacing(S.hero.facing, 16, 16); }
                """,
            "facing-twice" => """
                import RetroSharp.AI;
                SceneAsset Town = Scene.Load("town.tmj");
                enum Facing { Up, Down, Left, Right }
                struct Hero { i16 x; i16 y; SceneAsset room; Facing facing; Facing other; }
                static class S { static Hero hero; }
                void Main() { AI.ExposePlayer(S.hero.x, S.hero.y, S.hero.room); AI.ExposePlayerFacing(S.hero.other, 16, 16); AI.ExposePlayerFacing(S.hero.facing, 16, 16); }
                """,
            _ => throw new InvalidOperationException(kind),
        };

        WriteMinimalAssets(workspace.FullName);
        var rom = Path.Combine(workspace.FullName, $"diag-{kind}.gb");
        var result = Build("gb", source, rom, symbolsPath: null, baseDirectory: workspace.FullName);

        Assert.True(result.Failed, $"Expected diagnostic for '{kind}'.");
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(RetroSharp.Core.DiagnosticCodes.PluginSourceError, diagnostic.Code);
        Assert.NotNull(diagnostic.Location.Document);
        var actualText = diagnostic.Location.Document!.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length);
        Assert.Equal(expectedLocated, actualText);
        // For duplicate-name cases, verify the diagnostic points to the SECOND occurrence (not the first).
        if (kind is "duplicate-expose" or "duplicate-describe" or "new-game-also-emitted")
        {
            var expectedSecondStart = source.LastIndexOf(expectedLocated, StringComparison.Ordinal);
            Assert.Equal(expectedSecondStart, diagnostic.Location.Start);
        }

        Assert.Contains(expectedFragment, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(rom));
        Assert.False(Directory.Exists(rom + AIPlugin.CatalogSuffix));
    }

    private TargetBuildResult Build(
        string targetId,
        string source,
        string romPath,
        string? symbolsPath,
        string? baseDirectory = null)
    {
        var registry = new SdkPluginRegistry(
        [
            .. SdkRegistryResolver.ResolvePlugins([], includeHostPortable2D: true).Plugins,
            AIPlugin.Create(),
        ]);

        var input = new RetroSharpBuildInput(
            Sources: SdkProjectSources.Plain([new PhysicalNamespaceSourceFile("main.rcs", source)]),
            BaseDirectory: baseDirectory,
            Target: targetId,
            OutputPath: romPath,
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: symbolsPath,
            LibraryPaths: [TestRepository.Directory("sdk/RetroSharp.AI")],
            LibraryImports: [],
            PrimaryPath: "main.rcs",
            PluginPaths: [],
            AssetImports: [],
            CapacityReport: false,
            NoDefaultLibraries: false);

        return TargetBuildExecutor.Execute(input, registry, new StringWriter());
    }

    private static void WriteUiAssets(string dir)
    {
        WriteMinimalAssets(dir);
        File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(dir, "font.png"), overwrite: true);
    }

    // The assets the tests' programs load, rooted.tmj, a map that names its tileset file, tiles.tsj, by a rooted path, and
    // image-rooted.tmj, town.tmj with its tileset's image named by a rooted path.
    private static void WriteMinimalAssets(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "prompts"));
        File.WriteAllText(Path.Combine(dir, "prompts", "director.md"), "Direct the hero gently.");
        File.WriteAllText(
            Path.Combine(dir, "tiles.tsj"),
            """
            { "columns": 2, "image": "tiles.png", "imageheight": 8, "imagewidth": 16, "margin": 0, "name": "tiles", "spacing": 0, "tilecount": 2, "tileheight": 8, "tilewidth": 8, "type": "tileset" }
            """);
        TestPng.Write(Path.Combine(dir, "font.png"), 128, 8, (x, y) => (((x + y) & 1) == 0 ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : ((byte)0x00, (byte)0x00, (byte)0x00)));
        TestPng.Write(Path.Combine(dir, "tiles.png"), 16, 8, (x, y) => (x < 8 ? ((byte)0x20, (byte)0x40, (byte)0x60) : ((byte)0x80, (byte)0xA0, (byte)0xC0)));
        File.WriteAllText(
            Path.Combine(dir, "town.tmj"),
            """
            {
              "compressionlevel": -1,
              "height": 18,
              "infinite": false,
              "layers": [
                {
                  "data": [
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1
                  ],
                  "height": 18,
                  "id": 1,
                  "name": "scene",
                  "opacity": 1,
                  "type": "tilelayer",
                  "visible": true,
                  "width": 20,
                  "x": 0,
                  "y": 0
                }
              ],
              "nextlayerid": 2,
              "nextobjectid": 1,
              "orientation": "orthogonal",
              "properties": [
                {
                  "name": "retrosharpStreamY",
                  "type": "int",
                  "value": 0
                }
              ],
              "renderorder": "right-down",
              "tiledversion": "1.10.2",
              "tileheight": 8,
              "tilesets": [
                {
                  "columns": 2,
                  "firstgid": 1,
                  "image": "tiles.png",
                  "imageheight": 8,
                  "imagewidth": 16,
                  "margin": 0,
                  "name": "tiles",
                  "spacing": 0,
                  "tilecount": 2,
                  "tileheight": 8,
                  "tilewidth": 8
                }
              ],
              "tilewidth": 8,
              "type": "map",
              "version": "1.10",
              "width": 20
            }
            """);
        File.WriteAllText(
            Path.Combine(dir, "image-rooted.tmj"),
            File.ReadAllText(Path.Combine(dir, "town.tmj")).Replace(
                "\"image\": \"tiles.png\"",
                "\"image\": " + System.Text.Json.JsonSerializer.Serialize(Path.Combine(dir, "tiles.png")),
                StringComparison.Ordinal));
        File.WriteAllText(
            Path.Combine(dir, "rooted.tmj"),
            $$"""
            {
              "compressionlevel": -1,
              "height": 18,
              "infinite": false,
              "layers": [
                {
                  "data": [
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
                    1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1
                  ],
                  "height": 18,
                  "id": 1,
                  "name": "scene",
                  "opacity": 1,
                  "type": "tilelayer",
                  "visible": true,
                  "width": 20,
                  "x": 0,
                  "y": 0
                }
              ],
              "nextlayerid": 2,
              "nextobjectid": 1,
              "orientation": "orthogonal",
              "properties": [
                {
                  "name": "retrosharpStreamY",
                  "type": "int",
                  "value": 0
                }
              ],
              "renderorder": "right-down",
              "tiledversion": "1.10.2",
              "tileheight": 8,
              "tilesets": [
                { "firstgid": 1, "source": "{{Path.Combine(dir, "tiles.tsj").Replace("\\", "\\\\", StringComparison.Ordinal)}}" }
              ],
              "tilewidth": 8,
              "type": "map",
              "version": "1.10",
              "width": 20
            }
            """);
    }

    // #4393, #4423, #4437: the CLI's build of the Game Boy ROM writes its catalog beside it, which its record of inputs names
    // every file of; moved away from the sample, loading that catalog recognizes the ROM running headless by its mailbox
    // header, and its game reads the companion's prompt and the world's maps, with the terrain their external tilesets give.
    [Fact]
    public async Task A_catalog_made_from_the_build_recognizes_the_rom_and_serves_the_prompt_and_the_world_without_the_sources()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-bundle-");
        try
        {
            var plugin = SdkPluginPackageFixture.StageFromProject(
                Path.Combine(work.FullName, "plugins"), "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj");
            var rom = Path.Combine(work.FullName, "bin", "emberwick-ai.gb");
            var inputsPath = Path.Combine(work.FullName, "inputs.json");
            var log = new StringWriter();
            var exit = RetroSharp.Cli.CliRunner.Run(
                [
                    "--target", "gb", "--out", rom, "--inputs-out", inputsPath, "--lib-path", TestRepository.Directory("sdk/RetroSharp.AI"),
                    "--sdk-plugin-path", plugin, TestRepository.File("samples/emberwick-ai/emberwick-ai.retrosharp.json"),
                ],
                log,
                log);
            Assert.True(exit == 0, log.ToString());
            Assert.True(Directory.Exists(rom + AIGameBundle.CatalogSuffix), $"The build wrote no catalog beside the ROM:\n{log}");
            using var record = System.Text.Json.JsonDocument.Parse(File.ReadAllText(inputsPath));
            var inputs = record.RootElement.GetProperty("inputs").EnumerateArray().Select(input => Path.GetFullPath(input.GetString()!)).ToArray();
            var builtCatalog = BuiltCatalog.BesideRom(rom);
            var romBytes = File.ReadAllBytes(rom);

            Assert.All(
                builtCatalog.Files.Keys.Where(path => path != $"emberwick-ai.gb/{AIGameBundle.ManifestFileName}"),
                path => Assert.Contains(
                    inputs,
                    input => input.Replace(Path.DirectorySeparatorChar, '/').EndsWith(path["emberwick-ai.gb".Length..], StringComparison.Ordinal)
                        && File.ReadAllBytes(input).SequenceEqual(builtCatalog.Files[path])));
            var moved = builtCatalog.WriteTo(Path.Combine(work.FullName, "elsewhere"));
            var catalog = AIGameCatalog.Load(moved);
            var cpu = new GameBoyTestCpu(romBytes) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            cpu.RunFrames(40);
            var transport = new HeadlessEmulatorTransport(
                address => cpu.Wram((ushort)address),
                (address, value) => cpu.SetWram((ushort)address, (byte)value));
            await using var console = new AIConsole(
                catalog,
                transport,
                (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(), bundle.Root));
            var game = await console.GameAsync();
            Assert.True(game is not null, console.Recognition?.ToString());
            Assert.Equal("emberwick-ai.gb", game.Bundle.Name);
            var prompt = game.Runtime.LoadPrompts().Single(prompt => prompt.Role == "CompanionActions");
            Assert.Equal(File.ReadAllText(TestRepository.File("samples/emberwick-ai/prompts/companion.md")), prompt.Text);
            var world = game.Runtime.GetWorldSummary();
            Assert.Equal(["World", "Entry", "WestHall", "Vault", "Hall", "Chasm", "Lair", "House", "Cellar", "Beach"], world.Scenes.Select(scene => scene.Name));
            // Every room declares the classes of its tiles but the house and its cellar, whose tiles carry none (#4477, #4479).
            Assert.Equal(["World", "Entry", "WestHall", "Vault", "Hall", "Chasm", "Lair", "Beach"], world.Scenes.Where(scene => scene.DeclaredTerrain.Count > 0).Select(scene => scene.Name));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // The manifest file of the game bundle the build wrote beside the ROM at rom.
    private static string BundleManifestFile(string rom) =>
        Path.Combine(AIGameBundle.BesideRom(rom).Root, AIGameBundle.ManifestFileName);

    private static string FormatFailure(TargetBuildResult result) =>
        string.Join(Environment.NewLine, result.Errors.Concat(result.Diagnostics.Select(d => d.ToString())));

    private static Dictionary<string, ushort> ParseSymbolFile(string path) =>
        SymbolFileProjection.ParseSymbols(File.ReadAllText(path)).ToDictionary(symbol => symbol.Key, symbol => checked((ushort)symbol.Value.Address), StringComparer.Ordinal);
}
