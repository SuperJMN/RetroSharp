namespace RetroSharp.Language.Frontend;

/// <summary>
/// The instances of one kind of generic template being closed, one inside another, and the rule by which closing them ends
/// (#3109, #3113): an instance of a template being closed may be met again, which each walker refuses where it lays the
/// instance out, and an instance of the same template whose arguments strictly contain one of its arguments
/// (<c>Grow&lt;Pair&lt;T&gt;&gt;</c> inside <c>Grow&lt;T&gt;</c>) would expand without end. Each walker closes a type's
/// arguments before the type and each type once, so an argument met again is no longer being closed. The specializer
/// closes its struct, union and helper templates by it (<see cref="GenericSpecializationLowerer"/>), and the bind closes
/// a generic struct instance by it before it measures one (BoundTypes.Closes).
/// </summary>
internal sealed class GenericExpansion<TTemplate, TType>(Func<TType, IReadOnlyList<TType>> argumentsOf)
    where TTemplate : notnull
{
    private readonly List<(TTemplate Template, IReadOnlyList<TType> Arguments)> closing = [];

    /// <summary>Whether this instance is being closed now.</summary>
    public bool Closing(TTemplate template, IReadOnlyList<TType> arguments) =>
        closing.Any(active => Same(active.Template, template) && active.Arguments.SequenceEqual(arguments));

    /// <summary>The arguments of the instance of the same template being closed that this one grows from; null when none is.</summary>
    public IReadOnlyList<TType>? GrownFrom(TTemplate template, IReadOnlyList<TType> arguments) =>
        closing.FirstOrDefault(active => Same(active.Template, template) && Grows(arguments, active.Arguments, argumentsOf)).Arguments;

    public void Enter(TTemplate template, IReadOnlyList<TType> arguments) => closing.Add((template, arguments));

    public void Leave() => closing.RemoveAt(closing.Count - 1);

    /// <summary>Whether one of the arguments strictly contains one of those of an instance being closed: the rule by which closing ends.</summary>
    public static bool Grows(IReadOnlyList<TType> arguments, IReadOnlyList<TType> closing, Func<TType, IReadOnlyList<TType>> argumentsOf) =>
        arguments.Any(argument => closing.Any(smaller => StrictlyContains(argument, smaller, argumentsOf)));

    private static bool Same(TTemplate left, TTemplate right) => EqualityComparer<TTemplate>.Default.Equals(left, right);

    private static bool StrictlyContains(TType candidate, TType smaller, Func<TType, IReadOnlyList<TType>> argumentsOf) =>
        argumentsOf(candidate).Any(argument => EqualityComparer<TType>.Default.Equals(argument, smaller) || StrictlyContains(argument, smaller, argumentsOf));
}
