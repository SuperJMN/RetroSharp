# #891 residual-default reproducer

Historical diagnostics at the base revision below. The current #903/#904
candidate deliberately invalidates these equality expectations and replaces
them with authored-presence and successful frozen semantic tests. Do not add
these diagnostic probes to its desired-behavior test suite.

At `8721967f183d53f4b61b9f8684a1280a04601f70`, both probes passed. Passing means the residual coupling is present; these are diagnostics for #903/#904, not desired-behavior regressions or an acceptance gate.

Temporarily put this source in `src/RetroSharp.GameBoy.Tests/Issue891AuditProbes.cs`, run the command below, and remove it afterwards. The corrective tickets must replace equality with authored-presence and successful frozen-behavior tests.

```sh
dotnet test src/RetroSharp.GameBoy.Tests/RetroSharp.GameBoy.Tests.csproj -m:1 --filter 'FullyQualifiedName~Issue891_audit'
```

```csharp
namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using RetroSharp.Sdk.Plugin;
using Xunit;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Issue891_audit_reproduces_effect_pool_default_collapse()
    {
        SdkPluginEffectPoolDefinition Capture(string options)
        {
            SdkPluginEffectPoolDefinition? captured = null;
            var descriptor = new SdkPluginEffectPoolTransformationDescriptor("audit", context =>
            {
                captured = Assert.Single(context.Pools);
                throw new InvalidOperationException("audit captured effects");
            });
            var source = "void Main() { Effects.Pool(effects" + options + "); }";
            var error = Assert.Throws<InvalidOperationException>(() => ActorFrameworkLowerer.Lower(
                ParseGameBoySourceWithPortable2D(source), GameBoyTarget.Capabilities, true, true,
                effectPoolTransformation: descriptor));
            Assert.Equal("audit captured effects", error.Message);
            return Assert.IsType<SdkPluginEffectPoolDefinition>(captured);
        }

        Assert.Equal(Capture(""), Capture(", capacity: 8, requests: 8"));
    }

    [Fact]
    public void Issue891_audit_reproduces_projectile_definition_default_collapse()
    {
        SdkPluginProjectileDefinition Capture(string options)
        {
            SdkPluginProjectileDefinition? captured = null;
            var descriptor = new SdkPluginProjectilePoolTransformationDescriptor("audit", context =>
            {
                captured = Assert.Single(context.Definitions);
                throw new InvalidOperationException("audit captured projectile definition");
            });
            var source = """
                void Main() {
                    Sprite.Asset(shot_sprite, "shot.sprite.json");
                    Projectiles.Pool(shots);
                    Projectiles.Def(Shot, team: Hero, sprite: shot_sprite,
                        speedX: 1, speedY: 0, damage: 1, lifetime: 30,
                        hitboxWidth: 8, hitboxHeight: 8
                """ + options + "); }";
            var error = Assert.Throws<InvalidOperationException>(() => ActorFrameworkLowerer.Lower(
                ParseGameBoySourceWithPortable2D(source), GameBoyTarget.Capabilities, true, true,
                projectilePoolTransformation: descriptor));
            Assert.Equal("audit captured projectile definition", error.Message);
            return Assert.IsType<SdkPluginProjectileDefinition>(captured);
        }

        Assert.Equal(Capture(""), Capture(", behavior: Linear, tileCollision: None, bounceSpeedY: 0"));
    }
}
```
