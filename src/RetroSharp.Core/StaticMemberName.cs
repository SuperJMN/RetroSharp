namespace RetroSharp.Core;

/// <summary>
/// The one rule that names, in the lowered program, a static member of a class and a local the author's name for it
/// would mix up with another. No identifier holds <c>:</c>, and an identifier never starts with a digit, so the names it
/// gives never equal one another, nor a function or variable the author declares.
/// </summary>
public static class StaticMemberName
{
    /// <summary>
    /// The name a static method or static field has in the lowered program: its class's name in the program, <c>::</c>
    /// and its own name, as <c>Geometry::Move</c>; it also names the receiver of every instance method and interface
    /// body, <c>Class::this</c>.
    /// </summary>
    public static string Of(string owner, string member) => $"{owner}::{member}";

    /// <summary>
    /// The name of a local whose declaration reads, by its own name, a variable it hides (#2995), or of a value named like
    /// an enum (#2251): its name, <c>::</c> and how many declarations of that name it hides along its scopes, as
    /// <c>x::1</c>, so it differs from each of them and from the enum.
    /// </summary>
    public static string OfHidingLocal(string name, int depth) => $"{name}::{depth}";
}
