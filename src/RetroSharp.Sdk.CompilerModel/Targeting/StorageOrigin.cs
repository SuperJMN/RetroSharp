namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// What a variable of the user-local reserve is for, as the declaration that takes its storage says, so the storage
/// report reads it rather than the name the storage plan coins (#3474), as a synthesized symbol of Roslyn carries its
/// kind and its owner.
/// </summary>
public abstract record StorageOrigin
{
    private StorageOrigin()
    {
    }

    /// <summary>A variable of the program's own: a global, a field or a local its author declares.</summary>
    public static StorageOrigin Variable { get; } = new VariableOrigin();

    /// <summary>A local the compiler declares for a construct, such as an index evaluated once.</summary>
    public static StorageOrigin CompilerTemporary { get; } = new CompilerTemporaryOrigin();

    /// <summary>A variable of the program's own.</summary>
    public sealed record VariableOrigin : StorageOrigin;

    /// <summary>A local the compiler declares for a construct.</summary>
    public sealed record CompilerTemporaryOrigin : StorageOrigin;

    /// <summary>
    /// A local of a function's body that a call expanded in place: <paramref name="Function"/> as its author spells it,
    /// or null for a function of the SDK's.
    /// </summary>
    public sealed record InlinedLocal(string? Function) : StorageOrigin;

    /// <summary>
    /// The variable or field <paramref name="Name"/> whose type a library declares a pool of <paramref name="Group"/>, as a
    /// whole.
    /// </summary>
    public sealed record Pool(UserStorageGroup Group, string Name) : StorageOrigin;

    /// <summary>The slots of the pool <paramref name="Owner"/>, as a whole.</summary>
    public sealed record PoolSlots(Pool Owner) : StorageOrigin;

    /// <summary>Slot <paramref name="Slot"/> of the pool <paramref name="Owner"/>, or a member of it.</summary>
    public sealed record PoolSlot(Pool Owner, int Slot) : StorageOrigin;

    /// <summary>The pool's own field <paramref name="Field"/> beside its slots, by its path in the pool.</summary>
    public sealed record PoolField(Pool Owner, string Field) : StorageOrigin;

    /// <summary>
    /// A variable or field in a group without slots, or a member of it. A library's static field defaults to SDK
    /// state until a type in its layout declares a more specific group.
    /// </summary>
    public sealed record State(UserStorageGroup Group, string Path) : StorageOrigin
    {
        private static readonly UserStorageGroup SdkState = new("SDK state", null);

        public State(string path) : this(SdkState, path) => IsDefault = true;

        internal bool IsDefault { get; }
    }

    /// <summary>The origin of the field <paramref name="field"/> of the aggregate this is the origin of.</summary>
    public StorageOrigin OfField(string field, bool isArray) => this switch
    {
        Pool pool when isArray && field == pool.Group.SlotsField => new PoolSlots(pool),
        Pool pool => new PoolField(pool, field),
        PoolField pool => new PoolField(pool.Owner, $"{pool.Field}.{field}"),
        _ => this,
    };

    /// <summary>The origin of element <paramref name="index"/> of the array this is the origin of.</summary>
    public StorageOrigin OfElement(int index) => this is PoolSlots slots ? new PoolSlot(slots.Owner, index) : this;

    /// <summary>
    /// The origin of an aggregate at <paramref name="path"/> whose type a library declares in <paramref name="group"/>, or
    /// in none (null): a pool when the group has slots, a state otherwise. The outermost declared group wins.
    /// </summary>
    public StorageOrigin OfAggregate(string path, UserStorageGroup? group) => this switch
    {
        Pool or PoolSlots or PoolSlot or PoolField or State { IsDefault: false } => this,
        _ => group switch
        {
            { SlotsField: not null } => new Pool(group, path),
            not null => new State(group, path),
            _ => this,
        },
    };
}
