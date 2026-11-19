using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Ghostman.Tests;

/// <summary>
/// Builds an object with every saved property set to something, by reflection, so the result does not depend on
/// what the model looks like: every string is unique and names its property, every list has two entries, every
/// enum has its last value. Used to write a data.json that exercises the whole saved shape of a given version
/// (the files in Corpus/), and to notice when today's shape changes.
/// </summary>
public static class CorpusFiller
{
    public static object Fill(Type type)
    {
        var n = 0;
        return Make(type, "root", new List<Type>(), ref n)!;
    }

    static object? Make(Type type, string name, List<Type> stack, ref int n)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return $"{name} {++n}";
        if (type == typeof(bool)) return true;
        if (type == typeof(int)) return 0;          // indexes stay valid: the first collection, request, tab
        if (type == typeof(long)) return 1L;
        if (type == typeof(double)) return 100.5;
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Last();
        if (type == typeof(DateTime)) return new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        if (type == typeof(byte[])) return new byte[] { 1, 2, 3 };
        if (type.IsPrimitive || type == typeof(decimal) || type == typeof(Guid) || type == typeof(TimeSpan)) return Activator.CreateInstance(type);
        if (type == typeof(object) || type.IsInterface || type.IsAbstract || stack.Contains(type)) return null;

        stack.Add(type);
        try
        {
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                // A record with a primary constructor: its parameters are its saved properties.
                var ctor = type.GetConstructors().FirstOrDefault();
                if (ctor == null) return null;
                var args = new List<object?>();
                foreach (var p in ctor.GetParameters()) args.Add(Make(p.ParameterType, p.Name ?? "", stack, ref n));
                return ctor.Invoke(args.ToArray());
            }

            var made = Activator.CreateInstance(type)!;
            if (!FillCollection(made, name, stack, ref n)) FillProperties(made, stack, ref n);
            return made;
        }
        finally { stack.RemoveAt(stack.Count - 1); }
    }

    static void FillProperties(object target, List<Type> stack, ref int n)
    {
        foreach (var p in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            // Extension data holds what a newer version wrote (ADR 0049): not part of this version's shape.
            if (!p.CanRead || p.GetIndexParameters().Length > 0 || p.GetCustomAttribute<JsonIgnoreAttribute>() != null
                || p.GetCustomAttribute<JsonExtensionDataAttribute>() != null) continue;
            if (p.SetMethod is { IsPublic: true })
            {
                var value = Make(p.PropertyType, p.Name, stack, ref n);
                if (value != null) p.SetValue(target, value);
            }
            else if (p.GetValue(target) is { } existing) FillCollection(existing, p.Name, stack, ref n); // a get-only list is saved too
        }
    }

    /// <summary>Two entries for a list, one for a dictionary. False when <paramref name="target"/> is neither.</summary>
    static bool FillCollection(object target, string name, List<Type> stack, ref int n)
    {
        var type = target.GetType();
        var list = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>));
        if (list == null) return false;
        var item = list.GetGenericArguments()[0];
        if (item.IsGenericType && item.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
        {
            var kv = item.GetGenericArguments();
            var (key, value) = (Make(kv[0], name + " key", stack, ref n), Make(kv[1], name + " value", stack, ref n));
            if (key != null && value != null) ((IDictionary)target).Add(key, value);
            return true;
        }
        for (var i = 0; i < 2; i++)
            if (Make(item, name, stack, ref n) is { } entry) list.GetMethod("Add")!.Invoke(target, new[] { entry });
        return true;
    }
}
