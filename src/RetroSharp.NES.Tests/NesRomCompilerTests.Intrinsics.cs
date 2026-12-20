namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Signed_i8_relational_constants_compile_in_either_operand_order()
    {
        const string source = """
                              void Main() {
                                  i8 velocityY = -33;
                                  if (velocityY < -32) {
                                      velocityY += 1;
                                  }
                                  if (-32 > velocityY) {
                                      velocityY += 1;
                                  }
                              }
                              """;

        _ = ExplicitPortable2DTestHost.Nes.CompileSource(source);
    }
}
