namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Parser;
using Xunit;

public sealed class EvaluatedCallTests
{
    [Fact]
    public void Runtime_arguments_take_storage_in_source_order_and_reach_their_bound_slots()
    {
        var resource = new IdentifierSyntax("Map");
        var site = new FunctionCall("Write", [resource, new IdentifierSyntax("x"),
            new IdentifierSyntax("delta"), new IdentifierSyntax("y")]);
        var primitive = new Instruction.Primitive(site, null,
            [new(3, new ScalarValue("u8")), new(2, new ScalarValue("i8", 255)), new(1, new ScalarValue("u16"))], []);
        var next = 10;

        var call = Assert.IsType<EvaluatedCall>(EvaluatedCall.Materialize(primitive, _ => next++));

        Assert.Same(site, call.Bound);
        Assert.Collection(call.Parameters,
            argument => Assert.Same(resource, argument),
            argument => Assert.Equal(new ArgumentStorage(11, "u16"), Assert.IsType<EvaluatedArgument>(argument).Location),
            argument => Assert.Equal("-1", Assert.IsType<ConstantSyntax>(argument).Value),
            argument => Assert.Equal(new ArgumentStorage(10, "u8"), Assert.IsType<EvaluatedArgument>(argument).Location));
    }
}
