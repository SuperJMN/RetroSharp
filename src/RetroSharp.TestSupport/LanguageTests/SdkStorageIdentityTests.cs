namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// An SDK call's operand reads the storage its source names, at its width, on every target: locals,
/// fields, array elements, union cases and shadowed scopes reach <c>Camera.SetPosition</c> as the
/// value the program stored. Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class SdkStorageIdentityTests
{
    internal abstract ITargetUnderTest Target { get; }

    // The tests ask for the camera X 65336, -200 as a signed word, whose high byte a byte would lose: every target keeps
    // it over their one-column scenes, the NES's camera from -504 to 255 there (#3522).
    private int CameraTargetXAfterEightFrames(string source)
    {
        var run = Target.Run(source);
        run.RunFrames(8);
        return run.CameraTargetX;
    }

    [Theory]
    [InlineData("u16 position = 65336;", "position", 65336)]
    [InlineData("u8 position = 7;", "position", 7)]
    [InlineData("Actor actor; actor.x = 65336;", "actor.x", 65336)]
    [InlineData("u16 positions[3]; positions[2] = 65336;", "positions[2]", 65336)]
    [InlineData("Actor actors[3]; actors[2].x = 65336;", "actors[2].x", 65336)]
    [InlineData("Actor actors[3]; actors[2].x = 65336; u8 index = 2;", "actors[index].x", 65336)]
    [InlineData("Actor actors[3]; actors[2].x = 65336; Selection selection; selection.index = 2;", "actors[selection.index].x", 65336)]
    public void Sdk_operands_preserve_storage_and_word_width(string declarations, string operand, int expected)
    {
        var source = $$"""
            struct Position { u8 tag; u16 x; }
            struct Actor { u8 kind; u16 x; u8 active; }
            struct Selection { u8 index; }

            inline void SetPosition(u16 value) {
                Camera.SetPosition((i16)value, 0);
            }

            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                {{declarations}}
                SetPosition({{operand}});
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(expected, CameraTargetXAfterEightFrames(source));
    }

    [Theory]
    [InlineData("actor.coordinate")]
    [InlineData("actors[1].coordinate")]
    [InlineData("actors[index].coordinate")]
    public void Sdk_nested_fields_preserve_explicit_union_offsets_and_array_stride(string selectedStorage)
    {
        var source = $$"""
            struct Position { u8 tag; u16 x; }
            struct Hidden { u8 padding; }
            union Coordinate(Position, Hidden);
            struct Actor { u8 kind; Coordinate coordinate; u8 guard; }
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                Position position = { tag: 19, x: 65336 };
                Actor actor = { kind: 41, coordinate: position, guard: 73 };
                Actor actors[2];
                actors[1].coordinate = position;
                u8 index = 1;
                switch ({{selectedStorage}}) {
                    case Position selected { Camera.SetPosition((i16)selected.x, 0); }
                    case Hidden hidden { Camera.SetPosition(hidden.padding, 0); }
                }
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(65336, CameraTargetXAfterEightFrames(source));
    }

    [Fact]
    public void Ordinary_nested_struct_fields_can_feed_camera_coordinates()
    {
        const string source = """
            struct Position { u16 x; }
            struct Actor { Position position; }
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                Actor actor;
                actor.position.x = 65336;
                Camera.SetPosition((i16)actor.position.x, 0);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(65336, CameraTargetXAfterEightFrames(source));
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 65336)]
    public void Sdk_fields_resolve_the_innermost_scope_and_restore_the_outer_scope(bool restoreOuter, int expected)
    {
        var source = $$"""
            struct Position { u16 x; }
            inline void SetPosition(Position position) {
                Camera.SetPosition((i16)position.x, 0);
            }
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                Position position;
                position.x = 65336;
                {
                    Position position;
                    position.x = 5;
                    SetPosition(position);
                }
                {{(restoreOuter ? "SetPosition(position);" : "")}}
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(expected, CameraTargetXAfterEightFrames(source));
    }

    [Fact]
    public void Sdk_element_fields_resolve_the_array_of_the_innermost_scope()
    {
        const string source = """
            struct Actor { u16 x; }
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                Actor actors[2];
                actors[1].x = 65336;
                {
                    Actor actors[2];
                    actors[1].x = 5;
                    Camera.SetPosition((i16)actors[1].x, 0);
                }
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(5, CameraTargetXAfterEightFrames(source));
    }

    // An SDK operand's constant index outside its array is the language's error at the index, before the SDK resolves
    // the operand's storage (#2849).
    [Fact]
    public void An_sdk_operand_index_outside_its_array_is_an_error_at_the_index()
    {
        const string source = """
            struct Actor { u16 x; }
            void Main() {
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                Actor actors[2];
                Camera.SetPosition((i16)actors[2].x, 0);
            }
            """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.ArrayIndexOutOfRange);

        Assert.Equal("Index 2 is outside array 'actors', whose 2 elements are 0..1.", exception.Diagnostics.Single().Message);
    }
}
