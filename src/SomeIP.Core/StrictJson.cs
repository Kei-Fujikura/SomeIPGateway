using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SomeIP.Core;

// .NET 8 does not enforce constructor requirements, nullability or duplicate keys.
public static class StrictJson
{
    private record Member(string Name, Type Type, bool Required, bool Nullable);
    private static readonly ConcurrentDictionary<Type, Member[]> Contracts = new();

    private static Member[] Contract(Type type) => Contracts.GetOrAdd(type, t =>
    {
        var info = new NullabilityInfoContext();
        return t.GetConstructors().Single().GetParameters().Select(p =>
            new Member(p.Name!, p.ParameterType, !p.HasDefaultValue,
                info.Create(p).ReadState == NullabilityState.Nullable)).ToArray();
    });

    public static T Read<T>(string json, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.Parse(json);
        return Read<T>(doc.RootElement, options);
    }

    public static T Read<T>(JsonElement root, JsonSerializerOptions options)
    {
        Check(root, typeof(T), options);
        return root.Deserialize<T>(options) ?? throw new JsonException("JSON が空です。");
    }

    private static void Check(JsonElement element, Type type, JsonSerializerOptions options)
    {
        if (element.ValueKind == JsonValueKind.Null && type != typeof(JsonElement))
            throw new JsonException("null は指定できません。");
        if (element.ValueKind == JsonValueKind.Array)
        {
            var itemType = type.GetElementType() ?? typeof(JsonElement);
            foreach (var item in element.EnumerateArray()) Check(item, itemType, options);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;

        bool dictionary = type == typeof(Dictionary<string, string>);
        bool record = type.IsClass && type != typeof(string) && !type.IsArray && !dictionary;
        var members = record ? Contract(type) : [];
        var comparer = record && options.PropertyNameCaseInsensitive
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var keys = new HashSet<string>(comparer);
        foreach (var property in element.EnumerateObject())
        {
            if (!keys.Add(property.Name)) throw new JsonException($"項目が重複しています。{property.Name}");
            var member = members.FirstOrDefault(m => comparer.Equals(m.Name, property.Name));
            if (property.Value.ValueKind == JsonValueKind.Null && member?.Nullable == true) continue;
            Check(property.Value, member?.Type ?? (dictionary ? typeof(string) : typeof(JsonElement)), options);
        }
        foreach (var member in members)
            if (member.Required && !keys.Contains(member.Name))
                throw new JsonException($"必須項目がありません。{member.Name}");
    }
}
