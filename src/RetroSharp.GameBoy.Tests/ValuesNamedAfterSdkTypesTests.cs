namespace RetroSharp.GameBoy.Tests;

using Xunit;

/// <summary>
/// A value named after an SDK type builds, as C# reads <c>Color Color</c>: a value of that type names the type's
/// members through its name, and a value of another type hides the type, also before a member both declare (#2647).
/// </summary>
public sealed class ValuesNamedAfterSdkTypesTests
{
    [Fact]
    public void A_value_of_the_SDK_type_it_is_named_after_still_names_that_type_before_a_member()
    {
        // As C# reads 'Color Color': a field, a parameter and a local declared with the type they are named after, and a
        // local of another type whose field the SDK's enum also declares as a member.
        const string source = """
            import RetroSharp.Portable2D;

            struct Shine
            {
                Effect Effect;
                void Set() { Effect = Effect.Flash; }
            }

            u8 Read(Button Button) => Button == Button.A ? 1 : 0;

            struct Box { u8 Flash; }

            u8 Own()
            {
                Box Effect;
                Effect.Flash = 1;
                return Effect.Flash;
            }

            void Main()
            {
                Video.Init();
                Shine shine;
                shine.Set();
                Effect Effect = Effect.Flash;
                u8 total = Read(Button.B) + Own();
                if (Effect == Effect.Flash) { total += 1; }
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSource(source));
    }

    [Theory]
    [InlineData("Effect current = Effect.Flash; let Effect = current; u8 total = Effect == Effect.Flash ? 1 : 0;")]
    [InlineData("Fx Effect = Effect.Flash; u8 total = Effect == Effect.Flash ? 1 : 0;")]
    [InlineData("let Effect = Effect.Flash; u8 total = Effect == Effect.Flash ? 1 : 0;")]
    public void A_binding_named_after_an_SDK_type_it_does_not_declare_still_builds(string body)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            type Fx = Effect;

            void Main()
            {
                Video.Init();
                {{body}}
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSource(source));
    }
}
