namespace RetroSharp.AI.Host;

using System.Text.Json.Nodes;

/// <summary>Base type for strongly-typed decoded RAM values read from <c>AI.Expose</c> resources.</summary>
public abstract record AIValue
{
    public abstract JsonNode? ToJsonNode();
}

/// <summary>Decoded scalar value (<c>u8</c>, <c>i8</c>, <c>u16</c>, <c>i16</c>, <c>bool</c>, or <c>enum</c>).</summary>
public sealed record AIScalarValue(
    string WireType,
    long RawValue,
    bool? BoolValue = null,
    string? EnumName = null,
    bool IsEnum = false) : AIValue
{
    public override JsonNode ToJsonNode()
    {
        if (EnumName is not null)
        {
            return JsonValue.Create(EnumName)!;
        }

        if (BoolValue is { } flag)
        {
            return JsonValue.Create(flag)!;
        }

        if (RawValue is >= int.MinValue and <= int.MaxValue)
        {
            return JsonValue.Create((int)RawValue)!;
        }

        return JsonValue.Create(RawValue)!;
    }
}

/// <summary>Decoded struct/class aggregate preserving field declaration order.</summary>
public sealed record AIStructValue(
    string TypeName,
    IReadOnlyDictionary<string, AIValue> Fields) : AIValue
{
    public override JsonNode ToJsonNode()
    {
        var obj = new JsonObject();
        foreach (var entry in Fields)
        {
            obj[entry.Key] = entry.Value.ToJsonNode();
        }

        return obj;
    }
}

/// <summary>Decoded fixed-size array or <c>ActorSlots&lt;T, N&gt;</c> element list.</summary>
public sealed record AIArrayValue(
    string TypeName,
    IReadOnlyList<AIValue> Elements) : AIValue
{
    public override JsonNode ToJsonNode()
    {
        var arr = new JsonArray();
        foreach (var element in Elements)
        {
            arr.Add(element.ToJsonNode());
        }

        return arr;
    }
}

/// <summary>Decoded fixed <c>union</c> value containing only the active case's fields.</summary>
public sealed record AIUnionValue(
    string TypeName,
    byte Tag,
    string? ActiveCaseType,
    AIValue? Payload) : AIValue
{
    public override JsonNode ToJsonNode()
    {
        var obj = new JsonObject
        {
            ["tag"] = Tag,
            ["case"] = ActiveCaseType is null ? null : JsonValue.Create(ActiveCaseType),
            ["value"] = Payload?.ToJsonNode(),
        };
        return obj;
    }
}

/// <summary>Full decoded snapshot of all <c>AI.Expose</c> resources.</summary>
public sealed record AIStateSnapshot(IReadOnlyDictionary<string, AIValue> Resources)
{
    public JsonObject ToJsonNode()
    {
        var root = new JsonObject();
        foreach (var entry in Resources)
        {
            root[entry.Key] = entry.Value.ToJsonNode();
        }

        return root;
    }
}
