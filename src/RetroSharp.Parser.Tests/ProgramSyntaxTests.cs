namespace RetroSharp.Parser.Tests;

public sealed class ProgramSyntaxTests
{
    [Fact]
    public void Type_parameter_lists_are_those_of_every_generic_declaration_a_class_before_its_methods()
    {
        const string source = """
                              struct None { }
                              struct Pair<A> { A first; }
                              union Option<B>(None, B);
                              struct Pool<C>
                              {
                                  void Take<D>() { }
                                  static void Make<E>() { }
                              }
                              void Swap<F>() { }
                              """;
        var program = new RetroSharpParser().Parse(source).Value;

        var declared = program.TypeParameterLists.SelectMany(list => list.Where(parameter => parameter.IsDeclared && !parameter.IsInherited)).Select(parameter => parameter.Name);

        declared.Should().BeEquivalentTo("A", "B", "C", "D", "E", "F");
        declared.Should().ContainInOrder("C", "D", "E");
    }
}
