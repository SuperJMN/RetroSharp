namespace RetroSharp.TestSupport;

// One statement over bool and byte locals, measured as a fragment (CodegenResultCases.Fragment):
// a bool is always 0 or 1, so negating it, comparing into it, combining two of them or testing one
// for zero takes a few instructions with no branch to materialize 0 or 1 (#1275). Each target bounds
// the statement's cost below what a branch on the value would add.
internal static class BoolValueCodegenProgram
{
    internal static string Source(string statement) => CodegenResultCases.Fragment(
        "",
        """
        bool a = true;
        bool b = false;
        bool r = false;
        u8 x = 3;
        u8 y = 4;
        u8 v = 0;
        """,
        statement);
}
