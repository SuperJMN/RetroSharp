namespace RetroSharp.Sdk.Plugins.Portable2D;

/// <summary>
/// When code a document runs for one scene's objects (Tiled triggers, Tiled spawns) may run: in a program that activates
/// a scene (<see cref="Portable2DScenes.Activates"/>), only while no activation is pending, since the scene it reads is
/// being replaced; with several scenes, only while its own is active.
/// </summary>
internal sealed record Portable2DWorldGuard(bool Activates, int Scenes)
{
    /// <summary>The conditions under which code of the scene may run, none when it always may.</summary>
    public IReadOnlyList<string> Conditions(Sdk.Plugin.SdkPluginSymbol scene)
    {
        var conditions = new List<string>();
        if (Activates)
            conditions.Add("!Scene.IsActivating()");
        if (Scenes > 1)
            conditions.Add($"Scene.IsActive({scene.GlobalName})");
        return conditions;
    }

    /// <summary>
    /// The statements, run only under the scene's conditions, and the others, if any, run when one does not hold. Each
    /// condition is an if of its own, the scene's outermost: in the trigger loop that form measured cheaper than the
    /// conditions joined by <c>&amp;&amp;</c> (#3756).
    /// </summary>
    public string Guarded(Sdk.Plugin.SdkPluginSymbol scene, string statements, string otherwise = "") =>
        Conditions(scene).Aggregate(
            statements,
            (inner, condition) => $"if ({condition}) {{ {inner} }}{(otherwise.Length > 0 ? $" else {{ {otherwise} }}" : "")}");
}
