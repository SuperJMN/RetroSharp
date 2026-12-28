using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The names the compiler and the SDK declare in the author's program begin with <c>__rs_</c>, such as a receiver
/// method's or a generic specialization's (#3218), so an author's declaration of any kind that begins with it is one
/// error at its name, in the author's spelling, before any of those names is coined.
/// </summary>
public sealed class ReservedNameTests
{
    [Theory]
    [InlineData(
        """
        struct A { u8 x; }
        struct B { u8 y; }
        void Step(this A a) { a.x = 1; }
        void Step(this B b) { b.y = 2; }
        void __rs_recv_41_53746570() { }
        void Main() { A a; B b; a.Step(); b.Step(); __rs_recv_41_53746570(); }
        """,
        "__rs_recv_41_53746570")]
    [InlineData(
        "interface IValue { } struct Hero : IValue { } inline void Use<T>(T value) where T : IValue { } void __rs_gen_fn_0_4865726f() { } void Main() { Hero hero; Use(hero); }",
        "__rs_gen_fn_0_4865726f")]
    [InlineData("struct __rs_gen_struct_0_75 { u8 x; } void Main() { }", "__rs_gen_struct_0_75")]
    [InlineData("struct S { u8 __rs_union_tag; } void Main() { S s; s.__rs_union_tag = 1; }", "__rs_union_tag")]
    [InlineData("void Main() { u8 __rs_count = 1; __rs_count = 2; }", "__rs_count")]
    [InlineData("void Set(u8 __rs_value) { } void Main() { Set(1); }", "__rs_value")]
    [InlineData("enum Mode { __rs_idle, Run } void Main() { }", "__rs_idle")]
    [InlineData("static class Counter { static u8 __rs_total; } void Main() { }", "__rs_total")]
    public void A_declaration_of_a_reserved_name_is_one_error_at_its_name(string source, string name)
    {
        var parsed = new RetroSharpParser().Parse(source);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Prepared.Of(parsed.Value));

        var diagnostic = Assert.Single(thrown.Diagnostics);
        Assert.Equal(
            (DiagnosticCodes.ReservedName, source.IndexOf(name, StringComparison.Ordinal), name.Length),
            (diagnostic.Code, diagnostic.Location.Start, diagnostic.Location.Length));
        Assert.Equal(
            $"'{name}' begins with '__rs_', which only the compiler and the SDK may declare; give it a name that does not begin with '__rs_'.",
            diagnostic.Message);
    }
}
