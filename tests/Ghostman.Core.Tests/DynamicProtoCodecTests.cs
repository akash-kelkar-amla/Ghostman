using System.Text.Json.Nodes;
using Ghostman.Core.Grpc;
using Ghostman.Core.Tests.GrpcTest;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;

namespace Ghostman.Core.Tests;

/// <summary>
/// JSON ↔ protobuf for a type known only from a descriptor (ADR 0080, invariant 2): checked against the same message
/// compiled from Protos/echo.proto and Google.Protobuf's own JSON formatter.
/// </summary>
public class DynamicProtoCodecTests
{
    /// <summary>The test schema as a client gets it: built from bytes, its well-known imports left for the loader to fill in.</summary>
    internal static GrpcSchema Schema() => GrpcSchema.FromDescriptorSet(new FileDescriptorSet
    {
        File = { FileDescriptorProto.Parser.ParseFrom(EchoReflection.Descriptor.SerializedData) },
    }.ToByteArray());

    static MessageDescriptor Type(string method, bool output = false)
    {
        var m = Schema().FindMethod($"ghostman.test.Echo/{method}")!;
        return output ? m.OutputType : m.InputType;
    }

    static Everything Full() => new()
    {
        D = 1.5, F = 2.25f, I64 = -9_007_199_254_740_993, U64 = ulong.MaxValue, I32 = -42, Fx64 = 77, Fx32 = 88, B = true,
        S = "héllo \"quoted\"", By = ByteString.CopyFrom(1, 2, 250), U32 = uint.MaxValue, Color = Color.Green, Sfx32 = -3, Sfx64 = -4,
        Si32 = -5, Si64 = -6,
        Inner = new Inner { Label = "in", Numbers = { 1, 2, 3 } },
        Inners = { new Inner { Label = "a" }, new Inner { Numbers = { -1 } } },
        PackedLongs = { long.MinValue, 0, long.MaxValue },
        Names = { "x", "", "z" },
        Colors = { Color.Red, Color.Green },
        Counts = { ["one"] = 1, ["two"] = 2 },
        ById = { [-7] = new Inner { Label = "seven" }, [8] = new Inner() },
        Flags = { [true] = "yes", [false] = "no" },
        Nested = new Inner { Label = "oneof" },
        At = Timestamp.FromDateTime(new DateTime(2026, 12, 21, 10, 30, 0, DateTimeKind.Utc)),
        Took = Duration.FromTimeSpan(TimeSpan.FromMilliseconds(1500)),
        Extra = new Struct { Fields = { ["k"] = Value.ForString("v"), ["n"] = Value.ForNumber(3) } },
        Maybe = 0,
        AnyJson = Value.ForList(Value.ForBool(true), Value.ForNull()),
        Opt = 0,
        Unpacked = { 4, 5 },
        Mask = new FieldMask { Paths = { "a.b", "c" } },
        Ratios = { double.NaN, double.PositiveInfinity, -0.125 },
    };

    [Fact]
    public void Bytes_read_with_a_runtime_descriptor_give_the_JSON_the_compiled_type_gives()
    {
        var message = Full();

        var json = DynamicProtoCodec.ToJson(Type("Mirror"), message.ToByteArray());

        var expected = JsonFormatter.Default.Format(message);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(json)), $"expected {expected}\nactual {json}");
    }

    [Fact]
    public void JSON_written_with_a_runtime_descriptor_parses_as_the_same_compiled_message()
    {
        var message = Full();

        var bytes = DynamicProtoCodec.FromJson(Type("Mirror"), JsonFormatter.Default.Format(message));

        Assert.Equal(message, Everything.Parser.ParseFrom(bytes));
    }

    [Fact]
    public void Proto_field_names_numbers_as_strings_and_enum_numbers_are_accepted()
    {
        var bytes = DynamicProtoCodec.FromJson(Type("Mirror"),
            """{ "packed_longs": ["1", 2], "i32": "7", "color": 2, "by": "AQL6", "f": "Infinity", "u32": 1e3 }""");

        var parsed = Everything.Parser.ParseFrom(bytes);
        Assert.Equal([1L, 2L], parsed.PackedLongs);
        Assert.Equal(7, parsed.I32);
        Assert.Equal(Color.Green, parsed.Color);
        Assert.Equal(new byte[] { 1, 2, 250 }, parsed.By.ToByteArray());
        Assert.Equal(float.PositiveInfinity, parsed.F);
        Assert.Equal(1000u, parsed.U32);
    }

    [Fact]
    public void Empty_text_and_nulls_are_an_empty_message()
    {
        Assert.Empty(DynamicProtoCodec.FromJson(Type("Unary"), "  "));
        Assert.Empty(DynamicProtoCodec.FromJson(Type("Unary"), """{ "text": null }"""));
    }

    [Fact]
    public void The_example_message_names_every_field_and_is_accepted_back()
    {
        var example = DynamicProtoCodec.Example(Type("Mirror"));

        var parsed = Everything.Parser.ParseFrom(DynamicProtoCodec.FromJson(Type("Mirror"), example));
        var json = JsonNode.Parse(example)!.AsObject();
        Assert.Contains("packedLongs", json.Select(p => p.Key));
        Assert.Contains("text", json.Select(p => p.Key));
        Assert.DoesNotContain("nested", json.Select(p => p.Key));   // only the first member of a oneof
        Assert.Single(parsed.Inners);
        Assert.Single(parsed.Counts);
    }

    [Fact]
    public void The_example_of_a_recursive_message_ends()
    {
        Assert.Equal("{\n  \"child\": {}\n}", DynamicProtoCodec.Example(Type("Deep")).Replace("\r\n", "\n"));
    }

    [Fact]
    public void Null_for_a_Value_field_is_a_JSON_null_not_a_missing_field()
    {
        var parsed = Everything.Parser.ParseFrom(DynamicProtoCodec.FromJson(Type("Mirror"), """{ "any_json": null }"""));

        Assert.Equal(Value.KindOneofCase.NullValue, parsed.AnyJson.KindCase);
    }

    [Theory]
    [InlineData("""{ "nope": 1 }""", "no field \"nope\"")]
    [InlineData("""{ "inner": { "numbers": ["x"] } }""", "inner.numbers[0]")]
    [InlineData("""{ "i32": 3000000000 }""", "i32")]
    [InlineData("""{ "color": "BLUE" }""", "COLOR_UNSPECIFIED, RED, GREEN")]
    [InlineData("""{ "text": "a", "nested": {} }""", "only one of choice")]
    [InlineData("""{ "at": "yesterday" }""", "not a valid Timestamp")]
    [InlineData("""{ "b": "true" }""", "expected true or false")]
    [InlineData("[1]", "expected an object")]
    [InlineData("{ broken", "Not valid JSON")]
    public void A_message_that_does_not_fit_the_schema_names_the_field(string json, string expected)
    {
        var e = Assert.Throws<FormatException>(() => DynamicProtoCodec.FromJson(Type("Mirror"), json));

        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void Nesting_deeper_than_the_limit_is_refused_both_ways()
    {
        var deep = new Node();
        for (var i = 0; i < 70; i++) deep = new Node { Child = deep };
        var json = string.Concat(Enumerable.Repeat("""{"child":""", 70)) + "{}" + new string('}', 70);

        Assert.Throws<FormatException>(() => DynamicProtoCodec.ToJson(Type("Deep"), deep.ToByteArray()));
        Assert.Throws<FormatException>(() => DynamicProtoCodec.FromJson(Type("Deep"), json));
    }

    [Fact]
    public void Fields_the_schema_does_not_know_or_types_that_disagree_are_skipped()
    {
        // Everything's field 1 is a double and field 2 a float; Ping's are a string and an int32.
        var json = DynamicProtoCodec.ToJson(Type("Unary"), new Everything { D = 1, F = 2, S = "skipped" }.ToByteArray());

        Assert.Equal("{}", json);
    }

    [Fact]
    public void Garbage_bytes_are_a_format_error()
    {
        Assert.Throws<FormatException>(() => DynamicProtoCodec.ToJson(Type("Unary"), [0x0A, 0xFF]));
    }
}
