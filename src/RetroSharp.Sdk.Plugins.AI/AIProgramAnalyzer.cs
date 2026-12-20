namespace RetroSharp.Sdk.Plugins.AI;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Program analyzer for <c>RetroSharp.AI</c>: validates <c>AI.Expose</c>, <c>AI.ExposePlayer</c> /
/// <c>AI.ExposeCompanion</c>, <c>IAIActor</c>, the event enum <c>AI.Emit</c> takes
/// and the events <c>AI.EmitNewGame</c> marks,
/// <c>AI.Describe</c> / <c>AI.DescribeFile</c>, and <c>AI.Poll</c>; pins the contiguous mailbox and exposed
/// static storage via <see cref="SdkPluginProgramAnalysis.TrackStorage"/>; generates <c>__rs_ai_BuildId</c>
/// and <c>__rs_ai_Dispatch</c> specializations; and registers the post-link game catalog, whose bundle holds the game's manifest
/// (<see cref="AIGameBundlePlan"/>).
/// </summary>
internal static class AIProgramAnalyzer
{
    private const string AIQualifiedType = AIPlugin.PluginId + ".AI";
    private const string AIStateQualifiedType = AIPlugin.PluginId + ".__rs_ai_State";
    private const string IAIActorQualifiedType = AIPlugin.PluginId + ".IAIActor";
    private const string AIDialogueQualifiedType = AIPlugin.PluginId + ".AIDialogue";
    private const string AIDialogueStateQualifiedType = AIPlugin.PluginId + ".__rs_ai_DialogueState";
    private const string AIBarkQualifiedType = AIPlugin.PluginId + ".AIBark";
    private const string AIBarkStateQualifiedType = AIPlugin.PluginId + ".__rs_ai_BarkState";
    private const string DispatchPoint = "__rs_ai_Dispatch";
    private const string BuildIdPoint = "__rs_ai_BuildId";
    private const string SceneAssetType = "SceneAsset";
    private const int MaxActions = 255;

    public static void Analyze(SdkPluginProgramAnalysis analysis)
    {
        var view = analysis.View;
        if (view.Find(AIQualifiedType).Count == 0)
        {
            return;
        }

        var reported = false;
        void Report(SdkPluginSourceSpan span, string message)
        {
            reported = true;
            analysis.Report(span, message);
        }

        var enumsBySymbol = CollectEnums(view);
        var (allRunCalls, uniqueSpanCalls, liveEdges) = CollectReachedCalls(view);

        var exposeTargets = view.Find(AIQualifiedType + ".Expose").ToHashSet();
        var pollTargets = view.Find(AIQualifiedType + ".Poll").ToHashSet();
        var describeTargets = view.Find(AIQualifiedType + ".Describe").ToHashSet();
        var describeFileTargets = view.Find(AIQualifiedType + ".DescribeFile").ToHashSet();

        var polledContexts = CollectPolledContexts(allRunCalls, pollTargets);
        var (resources, placed) = CollectExposedResources(analysis, uniqueSpanCalls, exposeTargets, Report);
        var perception = CollectPerception(
            analysis,
            uniqueSpanCalls,
            view.Find(AIQualifiedType + ".ExposePlayer").ToHashSet(),
            view.Find(AIQualifiedType + ".ExposeCompanion").ToHashSet(),
            view.Find(AIQualifiedType + ".ExposePlayerFacing").ToHashSet(),
            Report);
        var bundleFiles = new AIGameBundleFiles(analysis, Report);
        var prompts = CollectPrompts(uniqueSpanCalls, describeTargets, describeFileTargets, bundleFiles, Report);
        var emitTargets = view.Find(AIQualifiedType + ".Emit").ToHashSet();
        var emitNewGameTargets = view.Find(AIQualifiedType + ".EmitNewGame").ToHashSet();
        var events = CollectEvents(allRunCalls, emitTargets.Union(emitNewGameTargets).ToHashSet(), Report);
        var newGameEvents = CollectNewGameEvents(liveEdges, emitTargets, emitNewGameTargets, Report);
        var (actors, allActions) = CollectActors(view, polledContexts, enumsBySymbol, Report);
        var (scenes, fonts) = CollectAssets(analysis, view, bundleFiles);
        var ui = CollectUI(analysis, view, liveEdges, fonts, Report);
        var bundle = bundleFiles.Plan();

        if (reported)
        {
            return;
        }

        var stateClass = view.Find(AIStateQualifiedType).SingleOrDefault()
            ?? throw new SdkPluginContractException($"RetroSharp.AI source library must declare '{AIStateQualifiedType}'.");
        var mailboxField = stateClass.Members.SingleOrDefault(member => member is { Kind: SdkPluginSymbolKind.Field, IsStatic: true, Name: "mailbox" })
            ?? throw new SdkPluginContractException($"'{AIStateQualifiedType}' must declare static field 'mailbox'.");
        var trackedMailbox = analysis.TrackStorage(new SdkPluginFieldPath(mailboxField, [], Indexed: false));

        var buildId = AIManifestRenderer.ComputeBuildId(resources, actors, events, newGameEvents, scenes, fonts, prompts, enumsBySymbol, ui, perception, placed);
        var generatedSource = GenerateSource(buildId, polledContexts, allActions);
        analysis.AddSource("ai", generatedSource);

        var plan = new AIManifestPlan(
            BuildId: buildId,
            Mailbox: trackedMailbox,
            Resources: resources,
            Actors: actors,
            Events: events,
            NewGameEvents: newGameEvents,
            Scenes: scenes,
            Fonts: fonts,
            Prompts: prompts,
            Viewport: (analysis.TargetConstant("Viewport", "Width"), analysis.TargetConstant("Viewport", "Height")),
            Ui: ui,
            Perception: perception,
            Placed: placed);

        analysis.DeclareSidecar(AIPlugin.CatalogSuffix, linked => bundle!.Render(plan, linked));
    }

    private static Dictionary<SdkPluginSymbol, AIEnumMetadata> CollectEnums(SdkPluginProgramView view)
    {
        var result = new Dictionary<SdkPluginSymbol, AIEnumMetadata>();
        foreach (var declaration in view.Declarations)
        {
            if (declaration.TypeKind != SdkPluginTypeKind.Enum)
            {
                continue;
            }

            var values = new SortedDictionary<int, string>();
            foreach (var member in declaration.Members)
            {
                if (member.Kind != SdkPluginSymbolKind.EnumMember || member.Value is not int numeric)
                {
                    continue;
                }

                values[numeric] = member.Name;
            }

            var wireType = declaration.Type?.Name
                ?? throw new SdkPluginContractException($"Enum symbol '{declaration.QualifiedName}' did not provide its storage scalar type.");
            var size = wireType switch
            {
                "u8" => 1,
                "u16" or "i16" => 2,
                _ => throw new SdkPluginContractException($"Enum symbol '{declaration.QualifiedName}' has unsupported storage type '{wireType}'."),
            };

            var stringMap = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);
            foreach (var entry in values)
            {
                stringMap[entry.Key.ToString(CultureInfo.InvariantCulture)] = entry.Value;
            }

            result[declaration] = new AIEnumMetadata(wireType, size, stringMap);
        }

        return result;
    }

    private static (
        IReadOnlyList<SdkPluginCall> AllRunCalls,
        IReadOnlyList<SdkPluginCall> UniqueSpanCalls,
        IReadOnlyList<SdkPluginCallEdge> LiveEdges) CollectReachedCalls(SdkPluginProgramView view)
    {
        if (view.Main is not { } main)
        {
            return ([], [], []);
        }

        var (allRuns, _) = SdkPluginCallWalk.Walk([main], live: false);
        var (_, liveEdges) = SdkPluginCallWalk.Walk([main], live: true);
        var seenSpans = new HashSet<SdkPluginSourceSpan>();
        var allRunCalls = new List<SdkPluginCall>();
        var uniqueSpanCalls = new List<SdkPluginCall>();

        foreach (var run in allRuns)
        {
            foreach (var runCall in run.Calls)
            {
                var call = runCall.Node.Call;
                if (call is null)
                {
                    continue;
                }

                allRunCalls.Add(call);
                if (seenSpans.Add(call.Span))
                {
                    uniqueSpanCalls.Add(call);
                }
            }
        }

        return (allRunCalls, uniqueSpanCalls, liveEdges);
    }

    private static AIUiManifestPlan? CollectUI(
        SdkPluginProgramAnalysis analysis,
        SdkPluginProgramView view,
        IReadOnlyList<SdkPluginCallEdge> liveEdges,
        IReadOnlyList<AIFontAssetPlan> fonts,
        Action<SdkPluginSourceSpan, string> report)
    {
        var fontsByName = fonts.ToDictionary(font => font.Name, StringComparer.Ordinal);
        var dialogue = CollectDialogueUI(analysis, view, liveEdges, fonts, fontsByName, report);
        var bark = CollectBarkUI(analysis, view, liveEdges, fonts, fontsByName, report);
        return dialogue is null && bark is null ? null : new AIUiManifestPlan(dialogue, bark);
    }

    private static AIDialogueManifestPlan? CollectDialogueUI(
        SdkPluginProgramAnalysis analysis,
        SdkPluginProgramView view,
        IReadOnlyList<SdkPluginCallEdge> liveEdges,
        IReadOnlyList<AIFontAssetPlan> fonts,
        IReadOnlyDictionary<string, AIFontAssetPlan> fontsByName,
        Action<SdkPluginSourceSpan, string> report)
    {
        var dialogueType = view.Find(AIDialogueQualifiedType).SingleOrDefault();
        if (dialogueType is null)
        {
            return null;
        }

        var dialogueMethods = dialogueType.Members
            .Where(member => member.Kind == SdkPluginSymbolKind.Function)
            .ToHashSet();
        var fontMethodNames = new HashSet<string>(StringComparer.Ordinal) { "Open", "OpenProactive", "Update" };

        var seenSites = new HashSet<(SdkPluginRun Caller, SdkPluginSourceSpan Span)>();
        var used = false;
        AIFontAssetPlan? chosenFont = null;

        foreach (var edge in liveEdges)
        {
            if (!dialogueMethods.Contains(edge.Callee.Function))
            {
                continue;
            }

            used = true;
            if (!fontMethodNames.Contains(edge.Callee.Function.Name) || !seenSites.Add((edge.Caller, edge.Call.Span)))
            {
                continue;
            }

            var fontArg = ArgumentByPositionOrName(edge.Call, 0, "font");
            if (fontArg is null)
            {
                continue;
            }

            ResolveFontAcrossCallers(
                fontArg,
                edge.Caller,
                liveEdges,
                fonts,
                fontsByName,
                "AIDialogue",
                ref chosenFont,
                report);
        }

        if (!used)
        {
            return null;
        }

        var stateClass = view.Find(AIDialogueStateQualifiedType).SingleOrDefault()
            ?? throw new SdkPluginContractException($"RetroSharp.AI source library must declare '{AIDialogueStateQualifiedType}'.");
        var mailboxField = stateClass.Members.SingleOrDefault(member => member is { Kind: SdkPluginSymbolKind.Field, IsStatic: true, Name: "mailbox" })
            ?? throw new SdkPluginContractException($"'{AIDialogueStateQualifiedType}' must declare static field 'mailbox'.");
        var tracked = analysis.TrackStorage(new SdkPluginFieldPath(mailboxField, [], Indexed: false));

        var cols = ReadTypeIntConstant(dialogueType, "Cols");
        var rows = ReadTypeIntConstant(dialogueType, "TextRows");
        var maxOptions = ReadTypeIntConstant(dialogueType, "MaxOptions");
        var optionChars = ReadTypeIntConstant(dialogueType, "OptionChars");
        var viewSwapMenuArg = ReadTypeIntConstant(dialogueType, "ViewSwapMenuArg");

        int ReadEnumCode(string enumName, string memberName)
        {
            var enumSymbol = view.Find(AIPlugin.PluginId + "." + enumName).SingleOrDefault()
                ?? throw new SdkPluginContractException($"RetroSharp.AI source library must declare enum '{AIPlugin.PluginId}.{enumName}'.");
            var member = enumSymbol.Members.SingleOrDefault(m =>
                m.Kind == SdkPluginSymbolKind.EnumMember && string.Equals(m.Name, memberName, StringComparison.Ordinal))
                ?? throw new SdkPluginContractException($"Enum '{enumSymbol.QualifiedName}' must declare member '{memberName}'.");
            return member.Value is int code
                ? code
                : throw new SdkPluginContractException($"Enum member '{enumSymbol.QualifiedName}.{memberName}' did not carry an integer value.");
        }

        var codes = new AIDialogueProtocolCodes(
            StateClosed: ReadEnumCode("AIDialogueState", "Closed"),
            StateWaitingAI: ReadEnumCode("AIDialogueState", "WaitingAI"),
            StateShowingPage: ReadEnumCode("AIDialogueState", "ShowingPage"),
            StateChoosingOption: ReadEnumCode("AIDialogueState", "ChoosingOption"),
            StateTyping: ReadEnumCode("AIDialogueState", "Typing"),
            RequestNone: ReadEnumCode("AIDialogueRequestKind", "None"),
            RequestTalk: ReadEnumCode("AIDialogueRequestKind", "Talk"),
            RequestSaid: ReadEnumCode("AIDialogueRequestKind", "Said"),
            RequestViewSwap: ReadEnumCode("AIDialogueRequestKind", "ViewSwap"),
            ViewSwapMenuArg: viewSwapMenuArg,
            ViewPage: ReadEnumCode("AIDialogueViewKind", "Page"),
            ViewMenu: ReadEnumCode("AIDialogueViewKind", "Menu"),
            ProactiveNone: ReadEnumCode("AIProactiveResult", "None"),
            ProactiveOpened: ReadEnumCode("AIProactiveResult", "Opened"),
            ProactiveRejectedBusy: ReadEnumCode("AIProactiveResult", "RejectedBusy"),
            ProactiveSuperseded: ReadEnumCode("AIProactiveResult", "Superseded"));

        return new AIDialogueManifestPlan(
            Mailbox: tracked,
            Cols: cols,
            Rows: rows,
            MaxOptions: maxOptions,
            OptionChars: optionChars,
            FontName: chosenFont?.Name ?? string.Empty,
            Characters: chosenFont?.PrintableCharacters ?? string.Empty,
            Codes: codes);
    }

    private static AIBarkManifestPlan? CollectBarkUI(
        SdkPluginProgramAnalysis analysis,
        SdkPluginProgramView view,
        IReadOnlyList<SdkPluginCallEdge> liveEdges,
        IReadOnlyList<AIFontAssetPlan> fonts,
        IReadOnlyDictionary<string, AIFontAssetPlan> fontsByName,
        Action<SdkPluginSourceSpan, string> report)
    {
        var barkType = view.Find(AIBarkQualifiedType).SingleOrDefault();
        if (barkType is null)
        {
            return null;
        }

        var barkUpdateTargets = view.Find(AIBarkQualifiedType + ".Update").ToHashSet();
        if (barkUpdateTargets.Count == 0)
        {
            return null;
        }

        var seenSites = new HashSet<(SdkPluginRun Caller, SdkPluginSourceSpan Span)>();
        int? chosenRow = null;
        AIFontAssetPlan? chosenFont = null;

        foreach (var edge in liveEdges)
        {
            if (!barkUpdateTargets.Contains(edge.Callee.Function))
            {
                continue;
            }

            // AIBark.Update wraps its body in `if (!Hud.UsesSprites)`: when compiled out on SMS/GG scrolling cameras,
            // no call inside the entered run is reachable, so bark storage and ui.bark are omitted.
            if (!edge.Callee.Calls.Any(inner => inner.Node.IsReachable))
            {
                continue;
            }

            if (!seenSites.Add((edge.Caller, edge.Call.Span)))
            {
                continue;
            }

            if (edge.Callee.TypeArguments is not [var rowArg, ..]
                || !int.TryParse(rowArg.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hudRow))
            {
                report(edge.Call.Span, "AIBark.Update requires a compile-time constant integer HUD row type argument (for example AIBark.Update<1>(Ui)).");
                continue;
            }

            if (chosenRow is null)
            {
                chosenRow = hudRow;
            }
            else if (chosenRow.Value != hudRow)
            {
                report(edge.Call.Span, $"AIBark.Update must use a single HUD row across the program (found row {hudRow} after row {chosenRow.Value}).");
                continue;
            }

            var fontArg = ArgumentByPositionOrName(edge.Call, 0, "font");
            if (fontArg is null)
            {
                continue;
            }

            ResolveFontAcrossCallers(
                fontArg,
                edge.Caller,
                liveEdges,
                fonts,
                fontsByName,
                "AIBark.Update",
                ref chosenFont,
                report);
        }

        if (chosenRow is null)
        {
            return null;
        }

        var stateClass = view.Find(AIBarkStateQualifiedType).SingleOrDefault()
            ?? throw new SdkPluginContractException($"RetroSharp.AI source library must declare '{AIBarkStateQualifiedType}'.");
        var mailboxField = stateClass.Members.SingleOrDefault(member => member is { Kind: SdkPluginSymbolKind.Field, IsStatic: true, Name: "mailbox" })
            ?? throw new SdkPluginContractException($"'{AIBarkStateQualifiedType}' must declare static field 'mailbox'.");
        var tracked = analysis.TrackStorage(new SdkPluginFieldPath(mailboxField, [], Indexed: false));

        var cols = ReadTypeIntConstant(barkType, "Cols");
        var maxChars = ReadTypeIntConstant(barkType, "MaxChars");

        return new AIBarkManifestPlan(
            Mailbox: tracked,
            Cols: cols,
            MaxChars: maxChars,
            HudRow: chosenRow.Value,
            FontName: chosenFont?.Name ?? string.Empty,
            Characters: chosenFont?.PrintableCharacters ?? string.Empty);
    }

    private static void ResolveFontAcrossCallers(
        SdkPluginArgument fontArg,
        SdkPluginRun caller,
        IReadOnlyList<SdkPluginCallEdge> liveEdges,
        IReadOnlyList<AIFontAssetPlan> fonts,
        IReadOnlyDictionary<string, AIFontAssetPlan> fontsByName,
        string apiName,
        ref AIFontAssetPlan? chosenFont,
        Action<SdkPluginSourceSpan, string> report)
    {
        var leafArgs = SdkPluginCallWalk.ResolveArguments(fontArg, caller, liveEdges);
        if (leafArgs.Count == 0)
        {
            leafArgs = [fontArg];
        }

        foreach (var leaf in leafArgs)
        {
            if (!TryResolveFontAsset(leaf, fonts, fontsByName, out var resolved))
            {
                report(leaf.Span, $"{apiName} requires a declared FontAsset so the game's manifest, game.ai.json, can publish its charset.");
                continue;
            }

            if (chosenFont is null)
            {
                chosenFont = resolved;
            }
            else if (!string.Equals(chosenFont.Name, resolved.Name, StringComparison.Ordinal))
            {
                report(leaf.Span, $"{apiName} calls must use a single declared FontAsset so the game's manifest, game.ai.json, can publish its charset (found '{resolved.Name}' after '{chosenFont.Name}').");
            }
        }
    }

    private static bool TryResolveFontAsset(
        SdkPluginArgument fontArg,
        IReadOnlyList<AIFontAssetPlan> fonts,
        IReadOnlyDictionary<string, AIFontAssetPlan> fontsByName,
        out AIFontAssetPlan resolved)
    {
        if (fontArg.Symbol is { Kind: SdkPluginSymbolKind.Global } global && fontsByName.TryGetValue(global.Name, out resolved!))
        {
            return true;
        }

        if (fonts.Count == 1)
        {
            resolved = fonts[0];
            return true;
        }

        resolved = null!;
        return false;
    }

    private static int ReadTypeIntConstant(SdkPluginSymbol typeSymbol, string constantName)
    {
        var member = typeSymbol.Members.SingleOrDefault(m => m.Kind == SdkPluginSymbolKind.Constant && string.Equals(m.Name, constantName, StringComparison.Ordinal))
            ?? throw new SdkPluginContractException($"'{typeSymbol.QualifiedName}' must declare constant '{constantName}'.");
        return member.Value is int value
            ? value
            : throw new SdkPluginContractException($"Constant '{typeSymbol.QualifiedName}.{constantName}' did not evaluate to an integer.");
    }

    private static IReadOnlyList<SdkPluginTypeReference> CollectPolledContexts(
        IReadOnlyList<SdkPluginCall> calls,
        IReadOnlySet<SdkPluginSymbol> pollTargets)
    {
        var contexts = new List<SdkPluginTypeReference>();
        foreach (var call in calls)
        {
            if (call.Target is null || !pollTargets.Contains(call.Target))
            {
                continue;
            }

            if (call.TypeArguments is [var contextType, ..] && !contexts.Any(existing => SameType(existing, contextType)))
            {
                contexts.Add(contextType);
            }
        }

        return contexts;
    }

    // The resources AI.Expose names, and the actors in them the host can place (AIPlacedActors).
    private static (IReadOnlyList<AIExposedResourcePlan> Resources, IReadOnlyList<AIPlacedActorPlan> Placed) CollectExposedResources(
        SdkPluginProgramAnalysis analysis,
        IReadOnlyList<SdkPluginCall> calls,
        IReadOnlySet<SdkPluginSymbol> exposeTargets,
        Action<SdkPluginSourceSpan, string> report)
    {
        var resources = new List<AIExposedResourcePlan>();
        var placed = new List<AIPlacedActorPlan>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var call in calls)
        {
            if (call.Target is null || !exposeTargets.Contains(call.Target) || call.Arguments.Count < 2)
            {
                continue;
            }

            var nameArg = ArgumentByPositionOrName(call, 0, "name");
            var storageArg = ArgumentByPositionOrName(call, 1, "storage");
            if (nameArg is null || storageArg is null)
            {
                continue;
            }

            if (nameArg.Constant is not string name || string.IsNullOrWhiteSpace(name))
            {
                report(nameArg.Span, "AI.Expose requires a non-empty compile-time constant string name.");
                continue;
            }

            if (!seenNames.Add(name))
            {
                report(nameArg.Span, $"AI resource name '{name}' is already exposed; give each AI.Expose call a unique name.");
                continue;
            }

            if (TrackStaticPath(analysis, storageArg, "AI.Expose", report) is not var (path, tracked))
            {
                continue;
            }

            var resource = new AIExposedResourcePlan(name, path, tracked);
            resources.Add(resource);
            placed.AddRange(AIPlacedActors.Collect(analysis, resource, storageArg.Span));
        }

        return (resources, placed);
    }

    // Tracks the static storage an argument names: a field path rooted at a static field, without an index.
    private static (SdkPluginFieldPath Path, SdkPluginTrackedStorage Tracked)? TrackStaticPath(
        SdkPluginProgramAnalysis analysis,
        SdkPluginArgument argument,
        string callName,
        Action<SdkPluginSourceSpan, string> report)
    {
        var path = argument.Path;
        if (path is null)
        {
            report(argument.Span, $"{callName} requires a static field or field path rooted at a static field, not a computed expression.");
            return null;
        }

        if (path.Indexed)
        {
            report(argument.Span, $"{callName} does not support indexed array elements; expose the enclosing static field or pool instead.");
            return null;
        }

        if (path.Root.Kind == SdkPluginSymbolKind.Local)
        {
            report(argument.Span, $"{callName} cannot expose local variable '{path.Root.Name}'; move it to a static field with whole-program storage.");
            return null;
        }

        if (path.Root.Kind == SdkPluginSymbolKind.Parameter)
        {
            report(argument.Span, $"{callName} cannot expose parameter '{path.Root.Name}'; expose a static field instead.");
            return null;
        }

        if (path.Root.Kind != SdkPluginSymbolKind.Field || !path.Root.IsStatic)
        {
            report(argument.Span, $"{callName} requires a static field or field path rooted at a static field; '{path.Root.QualifiedName}' is not a static field.");
            return null;
        }

        var invalidField = path.Fields.FirstOrDefault(field => field.Kind != SdkPluginSymbolKind.Field || field.IsStatic);
        if (invalidField is not null)
        {
            report(argument.Span, $"{callName} path contains invalid field '{invalidField.QualifiedName}'.");
            return null;
        }

        return (path, analysis.TrackStorage(path));
    }

    // AI.ExposePlayer and AI.ExposeCompanion: where the host reads the player's and the companion's position and room.
    private static AIPerceptionPlan? CollectPerception(
        SdkPluginProgramAnalysis analysis,
        IReadOnlyList<SdkPluginCall> calls,
        IReadOnlySet<SdkPluginSymbol> playerTargets,
        IReadOnlySet<SdkPluginSymbol> companionTargets,
        IReadOnlySet<SdkPluginSymbol> facingTargets,
        Action<SdkPluginSourceSpan, string> report)
    {
        AIPerceivedActorPlan? player = null;
        AIPerceivedActorPlan? companion = null;
        SdkPluginSourceSpan? companionSpan = null;
        AIPerceivedFacingPlan? facing = null;
        SdkPluginSourceSpan? facingSpan = null;
        foreach (var call in calls)
        {
            if (call.Target is { } facingTarget && facingTargets.Contains(facingTarget)
                && ArgumentByPositionOrName(call, 0, "facing") is { } facingArgument)
            {
                if (facing is not null)
                {
                    report(facingArgument.Span, "AI.ExposePlayerFacing is declared once, since the host perceives one player; remove this call.");
                }
                else if (TrackFacing(analysis, call, facingArgument, report) is { } tracked)
                {
                    facing = tracked;
                    facingSpan = facingArgument.Span;
                }

                continue;
            }

            var isPlayer = call.Target is { } target && playerTargets.Contains(target);
            var isCompanion = call.Target is { } other && companionTargets.Contains(other);
            if (!isPlayer && !isCompanion)
            {
                continue;
            }

            var callName = isPlayer ? "AI.ExposePlayer" : "AI.ExposeCompanion";
            var x = ArgumentByPositionOrName(call, 0, "x");
            var y = ArgumentByPositionOrName(call, 1, "y");
            var room = ArgumentByPositionOrName(call, 2, "room");
            if (x is null || y is null || room is null)
            {
                continue;
            }

            if ((isPlayer ? player : companion) is not null)
            {
                report(x.Span, $"{callName} is declared once, since the host perceives one {(isPlayer ? "player" : "companion")}; remove this call.");
                continue;
            }

            // The first argument in error is reported alone.
            // The room is a SceneAsset, as the parameter's type has it.
            if (TrackPerceivedCoordinate(analysis, x, "x", callName, report) is not { } trackedX
                || TrackPerceivedCoordinate(analysis, y, "y", callName, report) is not { } trackedY
                || TrackStaticPath(analysis, room, callName, report) is not var (roomPath, roomStorage))
            {
                continue;
            }

            var actor = new AIPerceivedActorPlan(trackedX, trackedY, new AIExposedResourcePlan("room", roomPath, roomStorage));
            if (isPlayer)
            {
                player = actor;
            }
            else
            {
                companion = actor;
                companionSpan = x.Span;
            }
        }

        if (companion is not null && player is null)
        {
            report(companionSpan!, "AI.ExposeCompanion places the companion relative to the player, so it needs AI.ExposePlayer too; declare where the player is.");
            return null;
        }

        if (facing is not null && player is null)
        {
            report(facingSpan!, "AI.ExposePlayerFacing says which way the player faces, so it needs AI.ExposePlayer too; declare where the player is.");
            return null;
        }

        return player is null ? null : new AIPerceptionPlan(player with { Facing = facing }, companion);
    }

    // AI.ExposePlayerFacing: the facing, a field of an enum that names the four directions the host reads by label, and the
    // body's size, constants, from which the host takes the body's centre.
    private static AIPerceivedFacingPlan? TrackFacing(
        SdkPluginProgramAnalysis analysis,
        SdkPluginCall call,
        SdkPluginArgument facing,
        Action<SdkPluginSourceSpan, string> report)
    {
        const string callName = "AI.ExposePlayerFacing";
        if (facing.Path is { } path)
        {
            // The u8 parameter takes a scalar field alone, a byte enum's or a number's.
            var (type, _, _) = AIManifestRenderer.PathType(path);
            if (type?.Symbol is not { TypeKind: SdkPluginTypeKind.Enum } symbol)
            {
                report(facing.Span, $"{callName} reads the facing from a field of an enum naming Up, Down, Left and Right, not a {type?.Name ?? "value"}.");
                return null;
            }

            var names = symbol.Members.Where(member => member.Kind == SdkPluginSymbolKind.EnumMember).Select(member => member.Name).ToHashSet(StringComparer.Ordinal);
            var lacks = new[] { "Up", "Down", "Left", "Right" }.Where(direction => !names.Contains(direction)).ToList();
            if (lacks.Count > 0)
            {
                report(facing.Span, $"{callName} reads the facing by the names Up, Down, Left and Right, which enum {symbol.Name} lacks ({string.Join(", ", lacks)}); name its directions so.");
                return null;
            }
        }

        if (TrackStaticPath(analysis, facing, callName, report) is not var (facingPath, facingStorage))
        {
            return null;
        }

        int? Size(int position, string name)
        {
            var argument = ArgumentByPositionOrName(call, position, name);
            if (argument is null)
            {
                return null;
            }

            if (argument.Constant is not int size)
            {
                report(argument.Span, $"{callName} takes the body's {name} as a constant number of pixels, not a stored value; write the size.");
                return null;
            }

            if (size is < 1 or > 255)
            {
                report(argument.Span, $"{callName} takes the body's {name} in pixels, 1..255, not {size}.");
                return null;
            }

            return size;
        }

        return Size(1, "width") is { } width && Size(2, "height") is { } height
            ? new AIPerceivedFacingPlan(new AIExposedResourcePlan("facing", facingPath, facingStorage), width, height)
            : null;
    }

    private static AIExposedResourcePlan? TrackPerceivedCoordinate(
        SdkPluginProgramAnalysis analysis,
        SdkPluginArgument argument,
        string name,
        string callName,
        Action<SdkPluginSourceSpan, string> report)
    {
        if (argument.Path is { } path)
        {
            var (type, isArray, _) = AIManifestRenderer.PathType(path);
            var isEnum = type?.Symbol is { TypeKind: SdkPluginTypeKind.Enum };
            var builtin = type is { Symbol: null } ? type.Name : null;
            if (isArray || !(builtin is "u8" or "i8" or "u16" or "i16" or "bool" || isEnum))
            {
                report(argument.Span, $"{callName} reads its {name} from a scalar field, not a {type?.Name ?? "value"}{(isArray ? " array" : string.Empty)}; pass the field that holds it.");
                return null;
            }

            if (builtin is not ("u8" or "i8" or "i16"))
            {
                report(argument.Span, $"{callName} reads its {name} as a number (u8, i8 or i16), not a {type!.Name}; pass the field that holds the coordinate.");
                return null;
            }
        }

        return TrackStaticPath(analysis, argument, callName, report) is var (tracked, storage)
            ? new AIExposedResourcePlan(name, tracked, storage)
            : null;
    }

    private static IReadOnlyList<AIPromptPlan> CollectPrompts(
        IReadOnlyList<SdkPluginCall> calls,
        IReadOnlySet<SdkPluginSymbol> describeTargets,
        IReadOnlySet<SdkPluginSymbol> describeFileTargets,
        AIGameBundleFiles bundleFiles,
        Action<SdkPluginSourceSpan, string> report)
    {
        var prompts = new List<AIPromptPlan>();
        var seenRoles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var call in calls)
        {
            if (call.Target is null)
            {
                continue;
            }

            var isInline = describeTargets.Contains(call.Target);
            var isFile = !isInline && describeFileTargets.Contains(call.Target);
            if (!isInline && !isFile)
            {
                continue;
            }

            var roleArg = ArgumentByPositionOrName(call, 0, "role");
            var payloadArg = ArgumentByPositionOrName(call, 1, isInline ? "prompt" : "path");
            if (roleArg is null || payloadArg is null)
            {
                continue;
            }

            if (roleArg.Constant is not string role || string.IsNullOrWhiteSpace(role))
            {
                report(roleArg.Span, $"{(isInline ? "AI.Describe" : "AI.DescribeFile")} requires a non-empty compile-time constant string role.");
                continue;
            }

            if (payloadArg.Constant is not string payload || string.IsNullOrWhiteSpace(payload))
            {
                report(payloadArg.Span, $"{(isInline ? "AI.Describe" : "AI.DescribeFile")} requires a non-empty compile-time constant string {(isInline ? "prompt" : "path")}.");
                continue;
            }

            if (!seenRoles.Add(role))
            {
                report(roleArg.Span, $"AI role '{role}' is already described; declare each role once.");
                continue;
            }

            if (isFile)
            {
                bundleFiles.Name(payload, payloadArg.Span, "AI.DescribeFile names");
            }

            prompts.Add(isInline
                ? new AIPromptPlan(role, "inline", Text: payload, Path: null)
                : new AIPromptPlan(role, "file", Text: null, Path: payload));
        }

        return prompts;
    }

    // The game's event enum: the type of the values the eventId of AI.Emit and AI.EmitNewGame takes in the reached runs, a
    // helper's forwarded parameter included, as the bind types them before their conversion to u8. A value of no enum type, a number, has
    // no name to publish; values of a second enum would give an id two names, so they are an error.
    private static IReadOnlyDictionary<string, string> CollectEvents(
        IReadOnlyList<SdkPluginCall> calls,
        IReadOnlySet<SdkPluginSymbol> emitTargets,
        Action<SdkPluginSourceSpan, string> report)
    {
        SdkPluginSymbol? eventEnum = null;
        var reportedSpans = new HashSet<SdkPluginSourceSpan>();
        foreach (var call in calls)
        {
            if (call.Target is not { } target || !emitTargets.Contains(target)
                || call.Arguments.FirstOrDefault(argument => argument.Parameter == target.Parameters[0]) is not { Type.Symbol: { TypeKind: SdkPluginTypeKind.Enum } emitted } eventId)
            {
                continue;
            }

            if (eventEnum is null)
            {
                eventEnum = emitted;
            }
            else if (emitted != eventEnum && reportedSpans.Add(eventId.Span))
            {
                report(eventId.Span, $"AI.Emit and AI.EmitNewGame take the values of one event enum, so that the game's manifest, game.ai.json, names each event id once; this one is a '{emitted.QualifiedName}', after '{eventEnum.QualifiedName}'. Emit every event as a member of '{eventEnum.QualifiedName}'.");
            }
        }

        if (eventEnum is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var sorted = new SortedDictionary<int, string>();
        foreach (var member in eventEnum.Members)
        {
            if (member.Kind != SdkPluginSymbolKind.EnumMember || member.Value is not int value)
            {
                continue;
            }

            if (value < 0 || value > 255)
            {
                report(member.Span!, $"Event enum member '{member.Name}' has value {value}, which is outside 0..255.");
                continue;
            }

            sorted[value] = member.Name;
        }

        var result = new Dictionary<string, string>(sorted.Count, StringComparer.Ordinal);
        foreach (var entry in sorted)
        {
            result[entry.Key.ToString(CultureInfo.InvariantCulture)] = entry.Value;
        }

        return result;
    }

    // The ids of the events that start a new playthrough: the values that reach AI.EmitNewGame's eventId on the live
    // edges, through a helper's unmodified parameter too, sorted. game.ai.json can list only a value known when the game
    // compiles, so another is an error; so is a listed id that a plain AI.Emit also takes (the one in EmitNewGame's own
    // body aside), which would start a new game where the source does not say so.
    private static IReadOnlyList<string> CollectNewGameEvents(
        IReadOnlyList<SdkPluginCallEdge> liveEdges,
        IReadOnlySet<SdkPluginSymbol> emitTargets,
        IReadOnlySet<SdkPluginSymbol> emitNewGameTargets,
        Action<SdkPluginSourceSpan, string> report)
    {
        var reportedSpans = new HashSet<SdkPluginSourceSpan>();
        var ids = new SortedSet<int>();
        foreach (var (leaf, values) in EventIds(emitNewGameTargets))
        {
            if (values is null)
            {
                if (reportedSpans.Add(leaf.Span))
                {
                    report(leaf.Span, "AI.EmitNewGame takes an event known when the game compiles, so that the game's manifest, game.ai.json, can list it as one that starts a new game; this one is only known when the game runs. Pass a member of the event enum, with one AI.EmitNewGame call for each.");
                }

                continue;
            }

            ids.UnionWith(values);
        }

        foreach (var (leaf, values) in EventIds(emitTargets))
        {
            if (values?.FirstOrDefault(ids.Contains, -1) is >= 0 and var id && reportedSpans.Add(leaf.Span))
            {
                report(leaf.Span, $"Event {id} starts a new game, since AI.EmitNewGame emits it, so the host archives episodic memory whenever it arrives; emitting it through AI.Emit too hides that. Emit it only through AI.EmitNewGame.");
            }
        }

        return [.. ids.Select(id => id.ToString(CultureInfo.InvariantCulture))];

        // Each value written for the eventId of a call to one of the targets (the AI.Emit in EmitNewGame's body aside) and
        // the ids it can take, each as the u8 the call writes, null when one is not known before the game runs.
        IEnumerable<(SdkPluginArgument Leaf, IReadOnlyList<int>? Values)> EventIds(IReadOnlySet<SdkPluginSymbol> targets)
        {
            foreach (var edge in liveEdges)
            {
                if (!targets.Contains(edge.Callee.Function) || emitNewGameTargets.Contains(edge.Caller.Function)
                    || edge.Call.Arguments.FirstOrDefault(argument => argument.Parameter == edge.Callee.Function.Parameters[0]) is not { } eventId)
                {
                    continue;
                }

                var leaves = SdkPluginCallWalk.ResolveArguments(eventId, edge.Caller, liveEdges);
                foreach (var leaf in leaves.Count == 0 ? [eventId] : leaves)
                {
                    yield return (leaf, leaf.Values is { } values && values.All(value => value is int)
                        ? [.. values.Cast<int>().Select(value => value & 0xFF)]
                        : null);
                }
            }
        }
    }

    private static (IReadOnlyList<AIActorPlan> Actors, IReadOnlyList<AIActionPlan> Actions) CollectActors(
        SdkPluginProgramView view,
        IReadOnlyList<SdkPluginTypeReference> polledContexts,
        IReadOnlyDictionary<SdkPluginSymbol, AIEnumMetadata> enumsBySymbol,
        Action<SdkPluginSourceSpan, string> report)
    {
        var actorInterfaces = view.Find(IAIActorQualifiedType).ToHashSet();
        if (actorInterfaces.Count == 0)
        {
            return ([], []);
        }

        var conformingTypes = view.Declarations
            .Where(declaration => declaration.TypeKind != SdkPluginTypeKind.Interface && ConformsTo(declaration, actorInterfaces))
            .OrderBy(declaration => declaration.QualifiedName, StringComparer.Ordinal)
            .ToArray();

        var actors = new List<AIActorPlan>();
        var allActions = new List<AIActionPlan>();
        var nextActionId = 1;

        foreach (var actorType in conformingTypes)
        {
            if (actorType.TypeKind == SdkPluginTypeKind.Union)
            {
                report(actorType.Span!, $"Union '{actorType.Name}' cannot implement IAIActor; declare a stateless class or struct instead.");
                continue;
            }

            if (actorType.TypeKind is not (SdkPluginTypeKind.Class or SdkPluginTypeKind.Struct))
            {
                report(actorType.Span!, $"Type '{actorType.Name}' cannot implement IAIActor; declare a stateless class or struct instead.");
                continue;
            }

            if (actorType.TypeParameters.Count > 0)
            {
                report(actorType.Span!, $"Generic type '{actorType.Name}' cannot implement IAIActor; declare a non-generic class or struct instead.");
                continue;
            }

            var hasInstanceField = false;
            foreach (var field in actorType.Members.Where(member => member.Kind == SdkPluginSymbolKind.Field && !member.IsStatic))
            {
                hasInstanceField = true;
                report(field.Span!, $"IAIActor type '{actorType.Name}' must be stateless and cannot declare instance field '{field.Name}'; store state in the context passed by ref to AI.Poll or in static fields.");
            }

            if (hasInstanceField)
            {
                continue;
            }

            var methods = CollectActorMethods(view, actorType);
            var tools = new List<AIActionPlan>();
            var seenMethodNames = new HashSet<string>(StringComparer.Ordinal);
            SdkPluginTypeReference? actorContextType = null;

            foreach (var method in methods)
            {
                if (!seenMethodNames.Add(method.Name))
                {
                    report(method.Span!, $"IAIActor '{actorType.Name}' declares duplicate action method '{method.Name}'; give each action a unique name.");
                    continue;
                }

                if (method.TypeParameters.Count > 0)
                {
                    report(method.Span!, $"IAIActor method '{actorType.Name}.{method.Name}' cannot be generic.");
                    continue;
                }

                if (method.Type is { Name: not "void" })
                {
                    report(method.Span!, $"IAIActor method '{actorType.Name}.{method.Name}' must return void.");
                    continue;
                }

                var isStatic = method.IsStatic;
                var nonReceiverParams = method.Parameters.Where(parameter => !parameter.IsReceiver).ToArray();
                if (nonReceiverParams.Length == 0 || !nonReceiverParams[0].IsRef || nonReceiverParams[0].Type is null)
                {
                    report(method.Span!, $"IAIActor method '{actorType.Name}.{method.Name}' must take its context as its first parameter by ref (for example 'ref GameState context').");
                    continue;
                }

                var contextType = nonReceiverParams[0].Type!;
                if (actorContextType is null)
                {
                    actorContextType = contextType;
                }
                else if (!SameType(actorContextType, contextType))
                {
                    report(method.Span!, $"IAIActor method '{actorType.Name}.{method.Name}' takes 'ref {contextType.Name}', but another method on '{actorType.Name}' takes 'ref {actorContextType.Name}'; all methods of an IAIActor must share one context type.");
                    continue;
                }

                if (!polledContexts.Any(polled => SameType(polled, contextType)))
                {
                    report(method.Span!, $"IAIActor method '{actorType.Name}.{method.Name}' takes 'ref {contextType.Name}', but no reachable AI.Poll call passes that context type.");
                    continue;
                }

                var parameters = new List<AIParameterPlan>();
                var offset = 0;
                var paramError = false;
                for (var i = 1; i < nonReceiverParams.Length; i++)
                {
                    var parameter = nonReceiverParams[i];
                    var paramSpan = parameter.Span ?? method.Span!;
                    if (parameter.IsRef || parameter.IsArray || parameter.Type is null)
                    {
                        report(paramSpan, $"Parameter '{parameter.Name}' of '{actorType.Name}.{method.Name}' must be a non-ref scalar or enum type.");
                        paramError = true;
                        continue;
                    }

                    if (!TryDescribeScalarOrEnumParameter(parameter.Type, enumsBySymbol, out var wireType, out var size, out var isEnum, out var enumValues))
                    {
                        report(paramSpan, $"Parameter '{parameter.Name}' of '{actorType.Name}.{method.Name}' has unsupported type '{parameter.Type.Name}'; IAIActor parameters must be scalar or enum types (u8, i8, u16, i16, bool, or enum).");
                        paramError = true;
                        continue;
                    }

                    parameters.Add(new AIParameterPlan(
                        Name: parameter.Name,
                        TypeName: parameter.Type.Name,
                        WireType: wireType,
                        Offset: offset,
                        Size: size,
                        IsEnum: isEnum,
                        EnumGlobalName: isEnum ? parameter.Type.GlobalName : null,
                        EnumValues: enumValues));
                    offset += size;
                }

                if (paramError)
                {
                    continue;
                }

                if (offset > AIPlugin.CmdArgsCapacity)
                {
                    report(method.Span!, $"IAIActor method '{actorType.Name}.{method.Name}' requires {offset} argument bytes, exceeding the {AIPlugin.CmdArgsCapacity} bytes mailbox argument limit.");
                    continue;
                }

                if (nextActionId > MaxActions)
                {
                    report(method.Span!, $"Program declares more than {MaxActions} IAIActor actions, exceeding the u8 action ID limit.");
                    continue;
                }

                var action = new AIActionPlan(
                    ActionId: (byte)nextActionId++,
                    Name: method.Name,
                    IsStatic: isStatic,
                    ActorGlobalName: actorType.GlobalName,
                    ContextType: contextType,
                    ArgsSize: offset,
                    Parameters: parameters);
                tools.Add(action);
                allActions.Add(action);
            }

            if (tools.Count > 0)
            {
                actors.Add(new AIActorPlan(
                    Name: actorType.Name,
                    QualifiedName: actorType.QualifiedName,
                    ContextType: actorContextType!.Symbol?.QualifiedName ?? actorContextType.Name,
                    Tools: tools));
            }
        }

        return (actors, allActions);
    }

    private static IReadOnlyList<SdkPluginSymbol> CollectActorMethods(SdkPluginProgramView view, SdkPluginSymbol actorType)
    {
        var classMethods = actorType.Members.Where(member => member.Kind == SdkPluginSymbolKind.Function);
        var receiverFunctions = view.Declarations.Where(declaration =>
            declaration.Kind == SdkPluginSymbolKind.Function
            && declaration.Parameters is [{ IsReceiver: true, Type.Symbol: var receiver }, ..]
            && receiver == actorType);

        return classMethods
            .Concat(receiverFunctions)
            .OrderBy(method => method.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static (IReadOnlyList<AISceneAssetPlan> Scenes, IReadOnlyList<AIFontAssetPlan> Fonts) CollectAssets(
        SdkPluginProgramAnalysis analysis,
        SdkPluginProgramView view,
        AIGameBundleFiles bundleFiles)
    {
        var scenes = new List<AISceneAssetPlan>();
        var fonts = new List<AIFontAssetPlan>();

        foreach (var declaration in view.Declarations)
        {
            if (declaration.Kind != SdkPluginSymbolKind.Global || declaration.Type is not { Symbol: null } globalType)
            {
                continue;
            }

            // A scene a statement loads has no selector value the game could expose it by, so the bundle leaves it out.
            if (string.Equals(globalType.Name, SceneAssetType, StringComparison.Ordinal) && declaration.Value is int value)
            {
                var reading = analysis.ReadResource(declaration);
                var path = reading.GetProperty("Path").GetString() ?? string.Empty;
                var tiles = new AISceneTilesPlan(
                    reading.GetProperty("SceneLayer").GetString() ?? string.Empty,
                    reading.GetProperty("FirstRow").GetInt32(),
                    reading.GetProperty("NamedTiles").EnumerateObject().ToDictionary(tile => tile.Name, tile => tile.Value.GetInt32(), StringComparer.Ordinal));
                scenes.Add(new AISceneAssetPlan(declaration.Name, path, value, tiles));
                bundleFiles.Name(path, declaration.Span!, $"SceneAsset '{declaration.Name}' loads");
                bundleFiles.Tilesets(path, reading, declaration.Span!);
            }
            else if (string.Equals(globalType.Name, "FontAsset", StringComparison.Ordinal))
            {
                var reading = analysis.ReadResource(declaration);
                var path = reading.GetProperty("Path").GetString() ?? string.Empty;
                var characters = reading.GetProperty("Characters").GetString() ?? string.Empty;
                var printableCharacters = reading.GetProperty("PrintableCharacters").GetString() ?? string.Empty;
                fonts.Add(new AIFontAssetPlan(declaration.Name, path, characters, printableCharacters));
                bundleFiles.Name(path, declaration.Span!, $"FontAsset '{declaration.Name}' loads");
            }
        }

        return (scenes, fonts);
    }

    private static string GenerateSource(
        ushort buildId,
        IReadOnlyList<SdkPluginTypeReference> polledContexts,
        IReadOnlyList<AIActionPlan> actions)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"pure u16 {BuildIdPoint}() {{ return {buildId}; }}");

        foreach (var contextType in polledContexts)
        {
            var matching = actions.Where(action => SameType(action.ContextType, contextType)).ToArray();
            if (matching.Length == 0)
            {
                continue;
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"bool {DispatchPoint}(ref {contextType.GlobalName} context, u8 actionId)");
            text.AppendLine("{");
            text.AppendLine("    switch (actionId)");
            text.AppendLine("    {");
            foreach (var action in matching)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"        case {action.ActionId}");
                text.AppendLine("        {");
                var argNames = new List<string>(action.Parameters.Count + 1) { "ref context" };
                for (var i = 0; i < action.Parameters.Count; i++)
                {
                    var param = action.Parameters[i];
                    var local = $"__p{i}";
                    EmitParameterDecode(text, param, local);
                    argNames.Add(local);
                }

                var argsList = string.Join(", ", argNames);
                if (action.IsStatic)
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"            {action.ActorGlobalName}.{action.Name}({argsList});");
                }
                else
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"            {action.ActorGlobalName} __actor;");
                    text.AppendLine(CultureInfo.InvariantCulture, $"            __actor.{action.Name}({argsList});");
                }

                text.AppendLine("            return true;");
                text.AppendLine("        }");
            }

            text.AppendLine("        default");
            text.AppendLine("        {");
            text.AppendLine("            return false;");
            text.AppendLine("        }");
            text.AppendLine("    }");
            text.AppendLine("}");
        }

        return text.ToString();
    }

    // Single-copy decode: read each host-written byte from cmdArgs exactly once into a local before operating on it.
    private static void EmitParameterDecode(StringBuilder text, AIParameterPlan param, string local)
    {
        var off = param.Offset;
        if (param.IsEnum)
        {
            if (param.Size == 1)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_b = __rs_ai_State.mailbox.cmdArgs[{off}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            {param.EnumGlobalName} {local} = ({param.EnumGlobalName}){local}_b;");
            }
            else
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_lo = __rs_ai_State.mailbox.cmdArgs[{off}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_hi = __rs_ai_State.mailbox.cmdArgs[{off + 1}];");
                var combined = string.Equals(param.WireType, "i16", StringComparison.Ordinal)
                    ? $"(i16)((u16){local}_lo | ((u16){local}_hi << 8))"
                    : $"((u16){local}_lo | ((u16){local}_hi << 8))";
                text.AppendLine(CultureInfo.InvariantCulture, $"            {param.EnumGlobalName} {local} = ({param.EnumGlobalName}){combined};");
            }

            return;
        }

        switch (param.WireType)
        {
            case "u8":
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local} = __rs_ai_State.mailbox.cmdArgs[{off}];");
                break;
            case "i8":
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_b = __rs_ai_State.mailbox.cmdArgs[{off}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            i8 {local} = (i8){local}_b;");
                break;
            case "bool":
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_b = __rs_ai_State.mailbox.cmdArgs[{off}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            bool {local} = {local}_b != 0;");
                break;
            case "u16":
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_lo = __rs_ai_State.mailbox.cmdArgs[{off}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_hi = __rs_ai_State.mailbox.cmdArgs[{off + 1}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            u16 {local} = (u16){local}_lo | ((u16){local}_hi << 8);");
                break;
            case "i16":
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_lo = __rs_ai_State.mailbox.cmdArgs[{off}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            u8 {local}_hi = __rs_ai_State.mailbox.cmdArgs[{off + 1}];");
                text.AppendLine(CultureInfo.InvariantCulture, $"            i16 {local} = (i16)((u16){local}_lo | ((u16){local}_hi << 8));");
                break;
            default:
                throw new SdkPluginContractException($"Unexpected AI parameter wire type '{param.WireType}'.");
        }
    }

    private static bool TryDescribeScalarOrEnumParameter(
        SdkPluginTypeReference type,
        IReadOnlyDictionary<SdkPluginSymbol, AIEnumMetadata> enumsBySymbol,
        out string wireType,
        out int size,
        out bool isEnum,
        out IReadOnlyDictionary<string, string>? enumValues)
    {
        if (type.Symbol is { TypeKind: SdkPluginTypeKind.Enum } enumSymbol && enumsBySymbol.TryGetValue(enumSymbol, out var metadata))
        {
            wireType = metadata.WireType;
            size = metadata.Size;
            isEnum = true;
            enumValues = metadata.Values;
            return true;
        }

        isEnum = false;
        enumValues = null;
        if (type.Symbol is not null)
        {
            wireType = string.Empty;
            size = 0;
            return false;
        }

        switch (type.Name)
        {
            case "u8":
            case "i8":
            case "bool":
                wireType = type.Name;
                size = 1;
                return true;
            case "u16":
            case "i16":
                wireType = type.Name;
                size = 2;
                return true;
            default:
                wireType = string.Empty;
                size = 0;
                return false;
        }
    }

    private static SdkPluginArgument? ArgumentByPositionOrName(SdkPluginCall call, int position, string parameterName)
    {
        foreach (var argument in call.Arguments)
        {
            if (argument.Parameter is { } parameter && string.Equals(parameter.Name, parameterName, StringComparison.Ordinal))
            {
                return argument;
            }
        }

        return position < call.Arguments.Count ? call.Arguments[position] : null;
    }

    private static bool SameType(SdkPluginTypeReference first, SdkPluginTypeReference second) =>
        first.Symbol == second.Symbol
        && (first.Symbol is not null || string.Equals(first.Name, second.Name, StringComparison.Ordinal))
        && first.Arguments.Count == second.Arguments.Count
        && first.Arguments.Zip(second.Arguments).All(pair => SameType(pair.First, pair.Second));

    internal static bool ConformsTo(SdkPluginSymbol type, IReadOnlySet<SdkPluginSymbol> interfaces)
    {
        var seen = new HashSet<SdkPluginSymbol>();
        var pending = new Stack<SdkPluginSymbol>(type.Conformances);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (interfaces.Contains(current))
            {
                return true;
            }

            if (!seen.Add(current))
            {
                continue;
            }

            foreach (var composed in current.Conformances)
            {
                pending.Push(composed);
            }
        }

        return false;
    }
}
