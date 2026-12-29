namespace RetroSharp.Parser;

public abstract class ExpressionSyntax : Syntax
{
    /// <summary>The parameter number of an argument forwarded by an expanded library call, excluding the receiver.</summary>
    public int? ArgumentPosition { get; internal set; }

    /// <summary>One value may supply several parameters. Give each binding its own position.</summary>
    public ExpressionSyntax AtArgument(int position)
    {
        var copy = (ExpressionSyntax)Copy();
        copy.ArgumentPosition = position;
        return copy;
    }
}