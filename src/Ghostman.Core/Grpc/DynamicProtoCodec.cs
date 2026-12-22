using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;

namespace Ghostman.Core.Grpc;

/// <summary>
/// Converts between the protobuf JSON mapping and wire bytes for a message type known only from its descriptor
/// (ADR 0080). Scalars, enums, nested and repeated (packed or not) fields, maps and oneofs are walked here; well-known
/// types (Timestamp, Duration, Struct, wrappers, ...) go through Google.Protobuf's own JSON parser and formatter.
/// Errors are <see cref="FormatException"/>s naming the field.
/// </summary>
public static class DynamicProtoCodec
{
    const int MaxDepth = 64;

    /// <summary>The well-known types compiled into Google.Protobuf, which have their own JSON forms. Any is not among them (it needs a type registry).</summary>
    static readonly Dictionary<string, MessageDescriptor> WellKnown = new[]
    {
        Timestamp.Descriptor, Duration.Descriptor, Struct.Descriptor, Value.Descriptor, ListValue.Descriptor, FieldMask.Descriptor,
        Empty.Descriptor, DoubleValue.Descriptor, FloatValue.Descriptor, Int64Value.Descriptor, UInt64Value.Descriptor,
        Int32Value.Descriptor, UInt32Value.Descriptor, BoolValue.Descriptor, StringValue.Descriptor, BytesValue.Descriptor,
    }.ToDictionary(d => d.FullName);

    // ---------------------------------------------------------------- example

    /// <summary>
    /// An example message as indented JSON: every field with a placeholder value of its type, one entry in each list
    /// and map, the first member of each oneof. A message type met again inside itself is <c>{}</c>, so recursive
    /// schemas end. What it writes is accepted by <see cref="FromJson"/>.
    /// </summary>
    public static string Example(MessageDescriptor type)
    {
        var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
            WriteExample(writer, type, []);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    static void WriteExample(Utf8JsonWriter writer, MessageDescriptor type, List<string> open)
    {
        if (type.FullName == Value.Descriptor.FullName) { writer.WriteNullValue(); return; }
        if (WellKnown.TryGetValue(type.FullName, out var known))
        {
            writer.WriteRawValue(JsonFormatter.Default.Format(known.Parser.ParseFrom(Array.Empty<byte>())), skipInputValidation: true);
            return;
        }
        writer.WriteStartObject();
        if (!open.Contains(type.FullName) && type.FullName != Any.Descriptor.FullName)
        {
            open.Add(type.FullName);
            foreach (var field in type.Fields.InDeclarationOrder())
            {
                if (field.FieldType == FieldType.Group) continue;
                if (field.RealContainingOneof is { } oneof && oneof.Fields[0] != field) continue;
                if (field.FieldType == FieldType.Message && field.MessageType.FullName == Any.Descriptor.FullName) continue;   // FromJson refuses Any
                writer.WritePropertyName(field.JsonName);
                if (field.IsMap)
                {
                    writer.WriteStartObject();
                    var key = field.MessageType.FindFieldByNumber(1);
                    writer.WritePropertyName(key.FieldType switch { FieldType.String => "key", FieldType.Bool => "true", _ => "0" });
                    WriteExampleValue(writer, field.MessageType.FindFieldByNumber(2), open);
                    writer.WriteEndObject();
                }
                else if (field.IsRepeated)
                {
                    writer.WriteStartArray();
                    WriteExampleValue(writer, field, open);
                    writer.WriteEndArray();
                }
                else WriteExampleValue(writer, field, open);
            }
            open.Remove(type.FullName);
        }
        writer.WriteEndObject();
    }

    static void WriteExampleValue(Utf8JsonWriter writer, FieldDescriptor field, List<string> open)
    {
        switch (field.FieldType)
        {
            case FieldType.Message: WriteExample(writer, field.MessageType, open); break;
            case FieldType.Enum: writer.WriteStringValue(field.EnumType.Values[0].Name); break;
            case FieldType.String: writer.WriteStringValue(""); break;
            case FieldType.Bytes: writer.WriteStringValue(""); break;
            case FieldType.Bool: writer.WriteBooleanValue(false); break;
            case FieldType.Int64 or FieldType.SInt64 or FieldType.SFixed64 or FieldType.UInt64 or FieldType.Fixed64: writer.WriteStringValue("0"); break;
            default: writer.WriteNumberValue(0); break;
        }
    }

    // ---------------------------------------------------------------- JSON -> bytes

    /// <summary>The message written as JSON, as wire bytes. Empty text is an empty message.</summary>
    public static byte[] FromJson(MessageDescriptor type, string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth * 2, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e) { throw new FormatException($"Not valid JSON: {e.Message}"); }
        using (doc) return EncodeMessage(type, doc.RootElement, "", 0);
    }

    static byte[] EncodeMessage(MessageDescriptor type, JsonElement json, string path, int depth)
    {
        if (depth > MaxDepth) throw new FormatException($"{Where(path)}nested more than {MaxDepth} levels deep.");
        if (type.FullName == Any.Descriptor.FullName) throw new FormatException($"{Where(path)}google.protobuf.Any is not supported yet.");
        if (WellKnown.TryGetValue(type.FullName, out var known))
        {
            try { return JsonParser.Default.Parse(json.GetRawText(), known).ToByteArray(); }
            catch (Exception e) when (e is InvalidProtocolBufferException or InvalidJsonException or FormatException)
            {
                throw new FormatException($"{Where(path)}not a valid {type.Name}: {e.Message}");
            }
        }
        if (json.ValueKind != JsonValueKind.Object) throw new FormatException($"{Where(path)}expected an object for {type.Name}.");

        var output = new MemoryStream();
        var writer = new CodedOutputStream(output);
        var oneofs = new Dictionary<OneofDescriptor, string>();
        foreach (var property in json.EnumerateObject())
        {
            var field = type.Fields.InDeclarationOrder().FirstOrDefault(f => f.JsonName == property.Name || f.Name == property.Name)
                ?? throw new FormatException($"{Where(path)}{type.Name} has no field \"{property.Name}\".");
            var fieldPath = path == "" ? property.Name : $"{path}.{property.Name}";
            var value = property.Value;
            if (value.ValueKind == JsonValueKind.Null && !(field.FieldType == FieldType.Message && field.MessageType.FullName == Value.Descriptor.FullName)) continue;
            if (field.RealContainingOneof is { } oneof && !oneofs.TryAdd(oneof, property.Name))
                throw new FormatException($"{Where(fieldPath)}\"{oneofs[oneof]}\" is already set, and only one of {oneof.Name} can be.");
            if (field.IsMap) WriteMap(writer, field, value, fieldPath, depth);
            else if (field.IsRepeated) WriteRepeated(writer, field, value, fieldPath, depth);
            else WriteValue(writer, field, value, fieldPath, depth);
        }
        writer.Flush();
        return output.ToArray();
    }

    static void WriteRepeated(CodedOutputStream writer, FieldDescriptor field, JsonElement json, string path, int depth)
    {
        if (json.ValueKind != JsonValueKind.Array) throw new FormatException($"{Where(path)}expected an array.");
        if (field.IsPacked && IsPackable(field.FieldType))
        {
            var packed = new MemoryStream();
            var inner = new CodedOutputStream(packed);
            var i = 0;
            foreach (var item in json.EnumerateArray()) WriteScalar(inner, field, item, $"{path}[{i++}]");
            inner.Flush();
            writer.WriteTag(field.FieldNumber, WireFormat.WireType.LengthDelimited);
            writer.WriteBytes(ByteString.CopyFrom(packed.ToArray()));
            return;
        }
        var index = 0;
        foreach (var item in json.EnumerateArray()) WriteValue(writer, field, item, $"{path}[{index++}]", depth);
    }

    static void WriteMap(CodedOutputStream writer, FieldDescriptor field, JsonElement json, string path, int depth)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new FormatException($"{Where(path)}expected an object (a map).");
        var keyField = field.MessageType.FindFieldByNumber(1);
        var valueField = field.MessageType.FindFieldByNumber(2);
        foreach (var entry in json.EnumerateObject())
        {
            var entryPath = $"{path}[\"{entry.Name}\"]";
            var output = new MemoryStream();
            var inner = new CodedOutputStream(output);
            WriteScalar(inner, keyField, MapKeyAsJson(keyField, entry.Name, entryPath), entryPath, tagged: true);
            if (entry.Value.ValueKind != JsonValueKind.Null) WriteValue(inner, valueField, entry.Value, entryPath, depth);
            inner.Flush();
            writer.WriteTag(field.FieldNumber, WireFormat.WireType.LengthDelimited);
            writer.WriteBytes(ByteString.CopyFrom(output.ToArray()));
        }
    }

    /// <summary>A map key (always a JSON string) as the JSON value its key type expects.</summary>
    static JsonElement MapKeyAsJson(FieldDescriptor keyField, string key, string path)
    {
        var text = keyField.FieldType switch
        {
            FieldType.String => JsonSerializer.Serialize(key),
            FieldType.Bool => key is "true" or "false" ? key : throw new FormatException($"{Where(path)}a bool map key must be \"true\" or \"false\"."),
            _ => JsonSerializer.Serialize(key),   // integer keys: the string form, which WriteScalar accepts
        };
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    static void WriteValue(CodedOutputStream writer, FieldDescriptor field, JsonElement json, string path, int depth)
    {
        if (field.FieldType == FieldType.Message)
        {
            var bytes = EncodeMessage(field.MessageType, json, path, depth + 1);
            writer.WriteTag(field.FieldNumber, WireFormat.WireType.LengthDelimited);
            writer.WriteBytes(ByteString.CopyFrom(bytes));
        }
        else WriteScalar(writer, field, json, path, tagged: true);
    }

    static void WriteScalar(CodedOutputStream writer, FieldDescriptor field, JsonElement json, string path, bool tagged = false)
    {
        if (field.FieldType == FieldType.Group) throw new FormatException($"{Where(path)}groups are not supported.");
        if (tagged) writer.WriteTag(field.FieldNumber, WireTypeOf(field.FieldType));
        switch (field.FieldType)
        {
            case FieldType.Double: writer.WriteDouble(Floating(json, path)); break;
            case FieldType.Float: writer.WriteFloat((float)Floating(json, path)); break;
            case FieldType.Int64: writer.WriteInt64(Integer<long>(json, path)); break;
            case FieldType.SInt64: writer.WriteSInt64(Integer<long>(json, path)); break;
            case FieldType.SFixed64: writer.WriteSFixed64(Integer<long>(json, path)); break;
            case FieldType.UInt64: writer.WriteUInt64(Integer<ulong>(json, path)); break;
            case FieldType.Fixed64: writer.WriteFixed64(Integer<ulong>(json, path)); break;
            case FieldType.Int32: writer.WriteInt32(Integer<int>(json, path)); break;
            case FieldType.SInt32: writer.WriteSInt32(Integer<int>(json, path)); break;
            case FieldType.SFixed32: writer.WriteSFixed32(Integer<int>(json, path)); break;
            case FieldType.UInt32: writer.WriteUInt32(Integer<uint>(json, path)); break;
            case FieldType.Fixed32: writer.WriteFixed32(Integer<uint>(json, path)); break;
            case FieldType.Bool:
                writer.WriteBool(json.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => throw new FormatException($"{Where(path)}expected true or false."),
                });
                break;
            case FieldType.String:
                writer.WriteString(json.ValueKind == JsonValueKind.String ? json.GetString()! : throw new FormatException($"{Where(path)}expected a string."));
                break;
            case FieldType.Bytes: writer.WriteBytes(ByteString.CopyFrom(Base64(json, path))); break;
            case FieldType.Enum: writer.WriteEnum(EnumNumber(field.EnumType, json, path)); break;
            default: throw new FormatException($"{Where(path)}field type {field.FieldType} is not supported.");
        }
    }

    static double Floating(JsonElement json, string path) => json.ValueKind switch
    {
        JsonValueKind.Number => json.GetDouble(),
        JsonValueKind.String => json.GetString() switch
        {
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "-Infinity" => double.NegativeInfinity,
            var s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => throw new FormatException($"{Where(path)}expected a number."),
        },
        _ => throw new FormatException($"{Where(path)}expected a number."),
    };

    /// <summary>An integer from a JSON number or string (64-bit values are strings in the protobuf JSON mapping).</summary>
    static T Integer<T>(JsonElement json, string path) where T : struct, IBinaryInteger<T>
    {
        var text = json.ValueKind switch
        {
            JsonValueKind.Number => json.GetRawText(),
            JsonValueKind.String => json.GetString()!,
            _ => throw new FormatException($"{Where(path)}expected a whole number."),
        };
        if (T.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) return value;
        // 1e3 or 5.0 are whole numbers too.
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == decimal.Truncate(d))
        {
            try { return T.CreateChecked(d); }
            catch (OverflowException) { }
        }
        throw new FormatException($"{Where(path)}\"{text}\" is not a whole number that fits a {typeof(T).Name}.");
    }

    static byte[] Base64(JsonElement json, string path)
    {
        if (json.ValueKind != JsonValueKind.String) throw new FormatException($"{Where(path)}expected base64 text.");
        var text = json.GetString()!.Replace('-', '+').Replace('_', '/');
        text = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { throw new FormatException($"{Where(path)}not valid base64."); }
    }

    static int EnumNumber(EnumDescriptor type, JsonElement json, string path)
    {
        if (json.ValueKind == JsonValueKind.Number && json.TryGetInt32(out var number)) return number;
        if (json.ValueKind == JsonValueKind.String && type.FindValueByName(json.GetString()!) is { } value) return value.Number;
        throw new FormatException($"{Where(path)}expected one of {string.Join(", ", type.Values.Select(v => v.Name))}.");
    }

    // ---------------------------------------------------------------- bytes -> JSON

    /// <summary>Wire bytes as the message's JSON, indented, fields in declaration order; fields this schema does not know are left out.</summary>
    public static string ToJson(MessageDescriptor type, byte[] bytes)
    {
        var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
            WriteMessage(writer, type, bytes, 0);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    static void WriteMessage(Utf8JsonWriter writer, MessageDescriptor type, byte[] bytes, int depth)
    {
        if (depth > MaxDepth) throw new FormatException($"Nested more than {MaxDepth} levels deep.");
        if (WellKnown.TryGetValue(type.FullName, out var known))
        {
            try { writer.WriteRawValue(JsonFormatter.Default.Format(known.Parser.ParseFrom(bytes)), skipInputValidation: true); }
            catch (InvalidProtocolBufferException e) { throw new FormatException($"{type.Name}: {e.Message}"); }
            return;
        }

        var values = Read(type, bytes);
        writer.WriteStartObject();
        foreach (var field in type.Fields.InDeclarationOrder())
        {
            if (!values.TryGetValue(field, out var list)) continue;
            writer.WritePropertyName(field.JsonName);
            if (field.IsMap) WriteMapJson(writer, field, list, depth);
            else if (field.IsRepeated)
            {
                writer.WriteStartArray();
                foreach (var item in list) WriteValueJson(writer, field, item, depth);
                writer.WriteEndArray();
            }
            else if (field.FieldType == FieldType.Message)
                WriteMessage(writer, field.MessageType, list.Cast<byte[]>().SelectMany(b => b).ToArray(), depth + 1);   // repeated occurrences merge
            else WriteValueJson(writer, field, list[^1], depth);   // the last occurrence wins
        }
        writer.WriteEndObject();
    }

    static void WriteMapJson(Utf8JsonWriter writer, FieldDescriptor field, List<object> entries, int depth)
    {
        var keyField = field.MessageType.FindFieldByNumber(1);
        var valueField = field.MessageType.FindFieldByNumber(2);
        writer.WriteStartObject();
        foreach (byte[] entry in entries)
        {
            var parts = Read(field.MessageType, entry);
            var key = parts.TryGetValue(keyField, out var k) ? k[^1] : Default(keyField);
            writer.WritePropertyName(key switch
            {
                bool b => b ? "true" : "false",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => key.ToString()!,
            });
            if (valueField.FieldType == FieldType.Message)
                WriteMessage(writer, valueField.MessageType, parts.TryGetValue(valueField, out var v) ? v.Cast<byte[]>().SelectMany(b => b).ToArray() : [], depth + 1);
            else WriteValueJson(writer, valueField, parts.TryGetValue(valueField, out var s) ? s[^1] : Default(valueField), depth);
        }
        writer.WriteEndObject();
    }

    static object Default(FieldDescriptor field) => field.FieldType switch
    {
        FieldType.String => "",
        FieldType.Bool => false,
        FieldType.Bytes => Array.Empty<byte>(),
        FieldType.Double or FieldType.Float => 0d,
        FieldType.Int64 or FieldType.SInt64 or FieldType.SFixed64 => 0L,
        FieldType.UInt64 or FieldType.Fixed64 => 0UL,
        FieldType.UInt32 or FieldType.Fixed32 => 0U,
        _ => 0,
    };

    static void WriteValueJson(Utf8JsonWriter writer, FieldDescriptor field, object value, int depth)
    {
        switch (value)
        {
            case byte[] bytes when field.FieldType == FieldType.Message: WriteMessage(writer, field.MessageType, bytes, depth + 1); break;
            case byte[] bytes: writer.WriteBase64StringValue(bytes); break;
            case string s: writer.WriteStringValue(s); break;
            case bool b: writer.WriteBooleanValue(b); break;
            case long l: writer.WriteStringValue(l.ToString(CultureInfo.InvariantCulture)); break;
            case ulong u: writer.WriteStringValue(u.ToString(CultureInfo.InvariantCulture)); break;
            case uint u: writer.WriteNumberValue(u); break;
            case double d when double.IsNaN(d): writer.WriteStringValue("NaN"); break;
            case double d when double.IsPositiveInfinity(d): writer.WriteStringValue("Infinity"); break;
            case double d when double.IsNegativeInfinity(d): writer.WriteStringValue("-Infinity"); break;
            case double d when field.FieldType == FieldType.Float: writer.WriteNumberValue((float)d); break;
            case double d: writer.WriteNumberValue(d); break;
            case int n when field.FieldType == FieldType.Enum:
                if (field.EnumType.FindValueByNumber(n) is { } named) writer.WriteStringValue(named.Name);
                else writer.WriteNumberValue(n);
                break;
            case int n: writer.WriteNumberValue(n); break;
            default: throw new FormatException($"{field.Name}: unexpected value {value}.");
        }
    }

    /// <summary>Every known field's values in wire order: scalars as CLR values, messages and bytes as byte arrays.</summary>
    static Dictionary<FieldDescriptor, List<object>> Read(MessageDescriptor type, byte[] bytes)
    {
        var values = new Dictionary<FieldDescriptor, List<object>>();
        var input = new CodedInputStream(bytes);
        try
        {
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var field = type.FindFieldByNumber(WireFormat.GetTagFieldNumber(tag));
                var wire = WireFormat.GetTagWireType(tag);
                if (field == null || field.FieldType == FieldType.Group)
                {
                    input.SkipLastField();
                    continue;
                }
                if (!values.TryGetValue(field, out var list)) values[field] = list = new();
                if (field.IsRepeated && IsPackable(field.FieldType) && wire == WireFormat.WireType.LengthDelimited)
                {
                    var packed = new CodedInputStream(input.ReadBytes().ToByteArray());
                    while (!packed.IsAtEnd) list.Add(ReadScalar(packed, field.FieldType));
                }
                else if (wire != WireTypeOf(field.FieldType)) input.SkipLastField();   // not what the schema says: treat as unknown
                else list.Add(field.FieldType is FieldType.Message ? input.ReadBytes().ToByteArray() : ReadScalar(input, field.FieldType));
                if (list.Count == 0) values.Remove(field);
            }
        }
        catch (InvalidProtocolBufferException e) { throw new FormatException($"{type.Name}: {e.Message}"); }
        return values;
    }

    static object ReadScalar(CodedInputStream input, FieldType type) => type switch
    {
        FieldType.Double => input.ReadDouble(),
        FieldType.Float => (double)input.ReadFloat(),
        FieldType.Int64 => input.ReadInt64(),
        FieldType.SInt64 => input.ReadSInt64(),
        FieldType.SFixed64 => input.ReadSFixed64(),
        FieldType.UInt64 => input.ReadUInt64(),
        FieldType.Fixed64 => input.ReadFixed64(),
        FieldType.Int32 => input.ReadInt32(),
        FieldType.SInt32 => input.ReadSInt32(),
        FieldType.SFixed32 => input.ReadSFixed32(),
        FieldType.UInt32 => input.ReadUInt32(),
        FieldType.Fixed32 => input.ReadFixed32(),
        FieldType.Bool => input.ReadBool(),
        FieldType.Enum => input.ReadEnum(),
        FieldType.String => input.ReadString(),
        FieldType.Bytes => input.ReadBytes().ToByteArray(),
        _ => throw new FormatException($"Field type {type} is not supported."),
    };

    // ---------------------------------------------------------------- shared

    static bool IsPackable(FieldType type) => type is not (FieldType.String or FieldType.Bytes or FieldType.Message or FieldType.Group);

    static WireFormat.WireType WireTypeOf(FieldType type) => type switch
    {
        FieldType.Double or FieldType.Fixed64 or FieldType.SFixed64 => WireFormat.WireType.Fixed64,
        FieldType.Float or FieldType.Fixed32 or FieldType.SFixed32 => WireFormat.WireType.Fixed32,
        FieldType.String or FieldType.Bytes or FieldType.Message => WireFormat.WireType.LengthDelimited,
        FieldType.Group => WireFormat.WireType.StartGroup,
        _ => WireFormat.WireType.Varint,
    };

    static string Where(string path) => path == "" ? "" : $"{path}: ";
}
