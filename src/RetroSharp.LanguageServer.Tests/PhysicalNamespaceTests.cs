using System.Text.Json.Nodes;
using Xunit;

namespace RetroSharp.LanguageServer.Tests;

/// <summary>
/// A layout whose files the host places in namespaces, as a project or library with <c>namespaceMode</c> <c>"physical"</c>
/// does: names are found through each file's namespace, its <c>using</c> directives and the roots, as the compiler finds them.
/// </summary>
public sealed class PhysicalNamespaceTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-lsp-");
    private readonly string levelBoard;
    private readonly string menuBoard;
    private readonly string librarySprite;
    private readonly string play;
    private readonly string title;
    private readonly string main;
    private readonly FakeHost host;

    public PhysicalNamespaceTests()
    {
        levelBoard = Write("level/board.rcs", "struct Board { u8 rows; }");
        menuBoard = Write("menu/board.rcs", "struct Board { u8 items; }\nstruct Sprite { }");
        librarySprite = Write("lib/sprite.rcs", "struct Sprite { }");
        play = Write("level/play.rcs", "void Play(Board board) { }\nvoid Show(Sprite sprite) { }");
        title = Write("title.rcs", "using Game.Menu;\nvoid Title(Board menu, Level.Board level) { }\nvoid Show(Sprite sprite) { }");
        main = Write("main.rcs", "void Main() { }\nvoid Draw(Sprite sprite) { }");
        host = new FakeHost(new CheckReport([], null))
        {
            Sources = [levelBoard, menuBoard, play, title, main],
            Libraries = [librarySprite],
            Namespaces = Physical(),
            NamespaceRoots = ["Game", "Lib"],
        };
    }

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public async Task A_receiver_overload_is_the_same_function_through_its_namespace_or_its_value()
    {
        await using var session = await Session.StartAsync(host);
        await session.OpenAsync(play);
        await session.ChangeAsync(play, """
            void Show<T>(this T value, u8 x) { }
            void Show<T>(this T value, i16 x) { }
            """);
        await session.OpenAsync(title);
        await session.ChangeAsync(title, """
            void Title(Level.Board board, i16 x)
            {
                Level.Show(board, x);
                board.Show(x);
            }
            """);

        Assert.Equal([(play, 1, 5), (title, 2, 10), (title, 3, 10)], await LocationsAsync(session, "textDocument/references", play, 1, 5));
    }

    [Fact]
    public async Task Two_types_of_one_name_in_two_folders_are_two_symbols_each_reached_through_its_namespace()
    {
        await using var session = await Session.StartAsync(host);
        await session.OpenAsync(title);

        Assert.Equal([(levelBoard, 0, 7)], await LocationsAsync(session, "textDocument/definition", play, 0, 10));
        Assert.Equal([(menuBoard, 0, 7)], await LocationsAsync(session, "textDocument/definition", title, 1, 11));
        Assert.Equal([(levelBoard, 0, 7)], await LocationsAsync(session, "textDocument/definition", title, 1, 29));
        Assert.Equal([(levelBoard, 0, 7), (play, 0, 10), (title, 1, 29)], await LocationsAsync(session, "textDocument/references", levelBoard, 0, 7));
        Assert.Equal([(menuBoard, 0, 7), (title, 1, 11)], await LocationsAsync(session, "textDocument/references", menuBoard, 0, 7));
    }

    // Every file reaches a root namespace by its names, after the namespaces its using directives open.
    [Fact]
    public async Task A_file_reaches_a_root_namespace_by_its_names_after_the_namespaces_it_opens()
    {
        await using var session = await Session.StartAsync(host);
        await session.OpenAsync(main);

        Assert.Equal([(librarySprite, 0, 7)], await LocationsAsync(session, "textDocument/definition", main, 1, 10));
        Assert.Equal([(librarySprite, 0, 7)], await LocationsAsync(session, "textDocument/definition", play, 1, 10));
        Assert.Equal([(menuBoard, 1, 7)], await LocationsAsync(session, "textDocument/definition", title, 2, 10));
    }

    [Fact]
    public async Task Completion_at_a_parameter_type_offers_the_names_the_file_reaches_as_written()
    {
        await using var session = await Session.StartAsync(host);
        await session.OpenAsync(main);

        var inLevel = await LabelsAsync(session, play, 0, 10);
        var inNoNamespace = await LabelsAsync(session, main, 1, 10);

        Assert.Contains("Board", inLevel);
        Assert.Contains("Sprite", inNoNamespace);
        Assert.DoesNotContain(inLevel.Concat(inNoNamespace), label => label is "Game_Level_Board" or "Game_Menu_Board" or "Lib_Sprite");
    }

    [Fact]
    public async Task The_same_files_in_other_namespaces_are_bound_again()
    {
        await using var session = await Session.StartAsync(host);
        await session.OpenAsync(play);
        Assert.Equal([(levelBoard, 0, 7)], await LocationsAsync(session, "textDocument/definition", play, 0, 10));

        host.Namespaces = new Dictionary<string, IReadOnlyList<string>>(Physical()) { [play] = ["Game", "Menu"] };

        Assert.Equal([(menuBoard, 0, 7)], await LocationsAsync(session, "textDocument/definition", play, 0, 10));
    }

    private Dictionary<string, IReadOnlyList<string>> Physical() => new()
    {
        [levelBoard] = ["Game", "Level"],
        [play] = ["Game", "Level"],
        [menuBoard] = ["Game", "Menu"],
        [title] = ["Game"],
        [librarySprite] = ["Lib"],
    };

    private static async Task<IReadOnlyList<string>> LabelsAsync(Session session, string path, int line, int character) =>
        (await session.RequestAsync("textDocument/completion", path, new JsonObject { ["line"] = line, ["character"] = character }))!.AsArray()
            .Select(item => item!["label"]!.GetValue<string>())
            .ToArray();

    private static async Task<IEnumerable<(string Path, int Line, int Column)>> LocationsAsync(Session session, string method, string path, int line, int character) =>
        (await session.RequestAsync(method, path, new JsonObject { ["line"] = line, ["character"] = character }))!.AsArray()
            .Select(location => (
                new Uri(location!["uri"]!.GetValue<string>()).LocalPath,
                location["range"]!["start"]!["line"]!.GetValue<int>(),
                location["range"]!["start"]!["character"]!.GetValue<int>()))
            .Order();

    private string Write(string name, string text)
    {
        var path = Path.Combine(workspace.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
