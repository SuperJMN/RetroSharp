namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A type parameter's name is local to its template: a program may name its own types like the type
/// parameters of the SDK's templates or of its own, and runs as it does with other names.
/// </summary>
public sealed class TypeParameterNameTests
{
    [Fact]
    public void Types_named_like_template_parameters_run_as_with_other_names()
    {
        var distinct = GameBoyCodegenRun.Run(TypeParameterNameProgram.Distinct());
        var colliding = GameBoyCodegenRun.Run(TypeParameterNameProgram.Colliding());

        distinct.AssertValues(TypeParameterNameProgram.Expected);
        colliding.AssertValues(TypeParameterNameProgram.Expected);
    }
}
