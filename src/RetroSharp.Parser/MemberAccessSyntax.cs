namespace RetroSharp.Parser;

public class MemberAccessSyntax : ExpressionSyntax
{
    public MemberAccessSyntax(ExpressionSyntax target, string member)
    {
        Target = target;
        Member = member;
    }

    public ExpressionSyntax Target { get; }
    public string Member { get; }

    /// <summary>
    /// The member of a union's layout the access reads, its name and whether it is a case field, as its field's declaration
    /// says (<see cref="StructFieldSyntax.Union"/>) and as Roslyn's bound member access refers to its field symbol: the pass
    /// that writes the access sets it; null for any other access. <see cref="With"/> and a copy keep it.
    /// </summary>
    public UnionLayoutMember? Union { get; init; }

    /// <summary>
    /// The member a path of names reaches from <paramref name="owner"/>, one access per name, such as an initializer entry's
    /// <see cref="StructFieldInitializerSyntax.Path"/>; the last reads <paramref name="union"/>, the member of a union's layout
    /// its field declares (<see cref="Union"/>).
    /// </summary>
    public static MemberAccessSyntax Along(ExpressionSyntax owner, IReadOnlyList<string> path, UnionLayoutMember? union = null) =>
        new(path.SkipLast(1).Aggregate(owner, (target, member) => new MemberAccessSyntax(target, member)), path[^1]) { Union = union };

    /// <summary>The field <paramref name="field"/> of <paramref name="owner"/>, along its <see cref="StructFieldSyntax.Path"/>.</summary>
    public static MemberAccessSyntax Along(ExpressionSyntax owner, StructFieldSyntax field) => Along(owner, field.Path, field.Union);

    /// <summary>The same member of another target, which stands for this access (<see cref="Syntax.RebuiltFrom"/>).</summary>
    public MemberAccessSyntax With(ExpressionSyntax target) => new MemberAccessSyntax(target, Member) { Union = Union }.Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitMemberAccess(this);
    }
}
