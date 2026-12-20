namespace RetroSharp.Sdk.Plugins.AI;

using RetroSharp.Sdk.Plugin;

/// <summary>What a step from a storage towards an actor in it enters.</summary>
internal enum AIPlacedStepKind
{
    /// <summary>The field <see cref="AIPlacedStep.Name"/> of a class or struct.</summary>
    Field,

    /// <summary>An array's element.</summary>
    Element,

    /// <summary>The case of a union at <see cref="AIPlacedStep.Case"/>, in declaration order.</summary>
    Case,
}

internal sealed record AIPlacedStep(AIPlacedStepKind Kind, string Name = "", int Case = 0);

/// <summary>
/// An actor an exposed resource holds, which the host can place on the screen: the steps from the resource's storage to
/// it, the name of its type as its author wrote it, and the fields its <c>X()</c>, <c>Y()</c> and <c>IsActive()</c>
/// return, each a path of field names from the actor.
/// </summary>
internal sealed record AIPlacedActorPlan(
    AIExposedResourcePlan Resource,
    IReadOnlyList<AIPlacedStep> Steps,
    string Name,
    IReadOnlyList<string> X,
    IReadOnlyList<string> Y,
    IReadOnlyList<string> Active);

/// <summary>
/// Where the actors of an exposed resource stand. An actor is a class or struct that implements Portable2D's
/// <c>IActor</c>, which already says whether it is active and where it is drawn: when its <c>IsActive()</c>,
/// <c>X()</c> and <c>Y()</c> each return a field of its own, the host reads those fields, and a look's caption names
/// the actor at that place. The game writes nothing more than its <c>AI.Expose</c>.
/// </summary>
internal static class AIPlacedActors
{
    // The interface the AI library declares over Portable2D's IActor, so that the language binds the name and the
    // plugin takes IActor as a symbol: a rename there breaks the library's build instead of leaving actors unplaced.
    private const string ActorMarkerQualifiedType = AIPlugin.PluginId + ".__rs_ai_Actor";

    /// <summary>
    /// The actors in <paramref name="resource"/>, found by walking its type: the fields of a class or struct, an array's
    /// element and a union's cases, as <see cref="AIManifestRenderer"/> gives them to every walk of an exposed type. The
    /// language holds no array inside an array's element (RS1103), so an actor lies in one array at most, whose length
    /// and stride its leaves carry. A type that holds itself, which the language refuses after this analysis (RS1203),
    /// is entered once. An actor type one of whose three methods returns no field of its own is warned about at
    /// <paramref name="at"/>, and left out.
    /// </summary>
    public static IReadOnlyList<AIPlacedActorPlan> Collect(SdkPluginProgramAnalysis analysis, AIExposedResourcePlan resource, SdkPluginSourceSpan at)
    {
        if (analysis.View.Find(ActorMarkerQualifiedType) is not [{ Conformances: [var actorInterface] }])
        {
            throw new SdkPluginContractException($"RetroSharp.AI source library must declare '{ActorMarkerQualifiedType}' over one interface.");
        }

        var placed = new List<AIPlacedActorPlan>();
        var warned = new HashSet<SdkPluginSymbol>();
        var steps = new List<AIPlacedStep>();
        var actorInterfaces = new HashSet<SdkPluginSymbol> { actorInterface };
        var active = new HashSet<string>(StringComparer.Ordinal);
        var (rootType, rootIsArray, _) = AIManifestRenderer.PathType(resource.Path);
        Walk(rootType, rootIsArray);
        return placed;

        void Walk(SdkPluginTypeReference? type, bool isArray)
        {
            if (isArray)
            {
                Enter(new AIPlacedStep(AIPlacedStepKind.Element), () => Walk(type, isArray: false));
                return;
            }

            if (type?.Symbol is not { } symbol)
            {
                return;
            }

            if (!active.Add(type.GlobalName))
            {
                return;
            }

            switch (symbol.TypeKind)
            {
                case SdkPluginTypeKind.Class or SdkPluginTypeKind.Struct when AIProgramAnalyzer.ConformsTo(symbol, actorInterfaces):
                    Place(symbol);
                    break;

                case SdkPluginTypeKind.Class or SdkPluginTypeKind.Struct:
                    foreach (var (field, fieldType) in AIManifestRenderer.FieldsOf(type))
                    {
                        Enter(new AIPlacedStep(AIPlacedStepKind.Field, field.Name), () => Walk(fieldType, field.IsArray));
                    }

                    break;

                case SdkPluginTypeKind.Union:
                    var cases = AIManifestRenderer.CasesOf(type);
                    for (var index = 0; index < cases.Count; index++)
                    {
                        var caseType = cases[index];
                        Enter(new AIPlacedStep(AIPlacedStepKind.Case, caseType.Name, index), () => Walk(caseType, isArray: false));
                    }

                    break;
            }

            active.Remove(type.GlobalName);
        }

        void Enter(AIPlacedStep step, Action walk)
        {
            steps.Add(step);
            walk();
            steps.RemoveAt(steps.Count - 1);
        }

        void Place(SdkPluginSymbol actor)
        {
            var fields = new List<IReadOnlyList<string>>();
            foreach (var (method, kind) in new[] { ("X", "u8, i8 or i16"), ("Y", "u8, i8 or i16"), ("IsActive", "bool") })
            {
                if (Returned(analysis.View, actor, method) is { } path)
                {
                    fields.Add(path);
                }
                else if (warned.Add(actor))
                {
                    analysis.Warn(at, $"AI.Expose exposes the fields of {actor.Name}, but a look's caption cannot say where one stands: its {method}() does not return a {kind} field of its own. Return the field that holds it, for the caption to name a {actor.Name} at its place.");
                }
            }

            if (fields.Count == 3)
            {
                placed.Add(new AIPlacedActorPlan(resource, [.. steps], actor.Name, fields[0], fields[1], fields[2]));
            }
        }
    }

    // The field a method of an actor returns: its body is one return of a place rooted at the receiver, a path of fields
    // with no element index; null for any other body. The language lets a function return a bare field only when its
    // type fits the result's (a u8, an i8 or an i16 for IActor's i16, a bool for its bool), so the field is a scalar
    // the host reads by the wire type its manifest leaf carries.
    private static IReadOnlyList<string>? Returned(SdkPluginProgramView view, SdkPluginSymbol actor, string method) =>
        view.RunsNamed(actor, method) is [{ Body: { } body }]
        && Statements(body).ToList() is [{ Kind: SdkPluginFlowKind.Return, Read: { Root.IsReceiver: true, Indexed: false, Fields.Count: > 0 } read }]
            ? [.. read.Fields.Select(field => field.Name)]
            : null;

    // The nodes of a body that are not sequences: what it runs and where it exits.
    private static IEnumerable<SdkPluginFlow> Statements(SdkPluginFlow flow) =>
        flow.Kind == SdkPluginFlowKind.Sequence ? flow.Children.SelectMany(Statements) : [flow];
}
