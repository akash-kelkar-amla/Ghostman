using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Tests;

/// <summary>Postman's {{$name}} generators (issue #242).</summary>
public class DynamicVariablesTests
{
    [Theory]
    [InlineData("{{$guid}}", @"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    [InlineData("{{$randomUUID}}", @"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    [InlineData("{{$timestamp}}", @"^\d{10}$")]
    [InlineData("{{$isoTimestamp}}", @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$")]
    [InlineData("{{$randomInt}}", @"^\d{1,4}$")]
    [InlineData("{{$randomBoolean}}", @"^(true|false)$")]
    [InlineData("{{$randomAlphaNumeric}}", @"^[a-z0-9]$")]
    public void Resolve_DynamicName_GeneratesPostmanFormatWithoutEnvironment(string text, string pattern) =>
        Assert.Matches(pattern, VariableResolver.Resolve(text, null));

    [Fact]
    public void Resolve_Timestamp_IsCurrentUnixSeconds()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var value = long.Parse(VariableResolver.Resolve("{{$timestamp}}", null));
        Assert.InRange(value, before, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    [Fact]
    public void Resolve_RandomInt_StaysWithinPostmansRange()
    {
        for (var i = 0; i < 200; i++)
            Assert.InRange(int.Parse(VariableResolver.Resolve("{{$randomInt}}", null)), 0, 1000);
    }

    [Fact]
    public void Resolve_EachOccurrence_GetsItsOwnValue()
    {
        var parts = VariableResolver.Resolve("{{$guid}} {{ $guid }}", null).Split(' ');
        Assert.NotEqual(parts[0], parts[1]);
    }

    [Fact]
    public void Resolve_UnknownDynamicName_IsLeftAsTyped() =>
        Assert.Equal("{{$nope}} {{$Guid}}", VariableResolver.Resolve("{{$nope}} {{$Guid}}", null));

    [Fact]
    public void Resolve_StoredVariableWithTheSameName_Wins()
    {
        var env = new EnvironmentSet { Vars = [new Variable { Key = "$guid", Value = "fixed" }] };
        Assert.Equal("fixed", VariableResolver.Resolve("{{$guid}}", env));
    }

    [Fact]
    public void Resolve_MixesStoredAndDynamicVariables()
    {
        var env = new EnvironmentSet { Vars = [new Variable { Key = "base", Value = "http://x.test" }] };
        Assert.Matches(@"^http://x\.test/\d{10}$", VariableResolver.Resolve("{{base}}/{{$timestamp}}", env));
    }

    [Fact]
    public void RequestBuilder_ResolvesDynamicVariables_InUrlHeadersBodyAndAuth()
    {
        var r = new RequestDef
        {
            Method = "POST",
            Url = "http://x.test/items/{{$randomInt}}",
            Body = "{\"id\":\"{{$guid}}\"}",
            Auth = new AuthDef { Type = AuthType.Bearer, Token = "{{$randomAlphaNumeric}}" },
        };
        r.Headers.Add(new() { Key = "X-Request-Id", Value = "{{$randomUUID}}" });

        var plan = RequestBuilder.Resolve(r, null);

        Assert.Matches(@"^http://x\.test/items/\d{1,4}$", plan.Url);
        Assert.Matches(@"^\{""id"":""[0-9a-f-]{36}""\}$", plan.Body);
        Assert.Matches(@"^Bearer [a-z0-9]$", plan.Headers.Single(h => h.Name == "Authorization").Value);
        Assert.Matches(@"^[0-9a-f-]{36}$", plan.Headers.Single(h => h.Name.Equals("X-Request-Id", StringComparison.OrdinalIgnoreCase)).Value);
    }

    [Fact]
    public void IsKnown_DynamicName_IsKnownWithoutAnyScope()
    {
        Assert.True(VariableScope.IsKnown(null, "$guid"));
        Assert.False(VariableScope.IsKnown(null, "$nope"));
    }

    [Fact]
    public void Names_DollarPrefix_OffersDynamicNamesAlongsideStoredOnes()
    {
        var scope = new EnvironmentSet { Vars = [new Variable { Key = "$rand", Value = "1" }, new Variable { Key = "base", Value = "x" }] };

        Assert.Equal(["$rand", "$randomAlphaNumeric", "$randomBoolean", "$randomInt", "$randomUUID"], VariableScope.Names(scope, "$rand"));
        Assert.Equal(["$rand", "base"], VariableScope.Names(scope, ""));   // no "$": stored names only
        Assert.Equal(["$timestamp"], VariableScope.Names(null, "$ti"));
    }
}
