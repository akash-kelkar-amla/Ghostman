using Ghostman.Core.Grpc;
using Ghostman.Core.Models;

namespace Ghostman.Core.Tests;

/// <summary>A gRPC request's auth as metadata (ADR 0080): the header-shaped kinds go out, the rest are refused.</summary>
public class GrpcAuthTests
{
    static string Resolve(string text) => text.Replace("{{token}}", "abc");

    static (string Key, string Value)[] Entries(AuthDef auth) =>
        GrpcAuth.Metadata(auth, Resolve).Metadata.Select(m => (m.Key, m.Value)).ToArray();

    [Fact]
    public void Bearer_sends_an_authorization_entry_with_variables_resolved_and_the_prefix_not_doubled()
    {
        Assert.Equal([("authorization", "Bearer abc")], Entries(new AuthDef { Type = AuthType.Bearer, Token = "{{token}}" }));
        Assert.Equal([("authorization", "Bearer abc")], Entries(new AuthDef { Type = AuthType.Bearer, Token = "Bearer abc" }));
        Assert.Empty(Entries(new AuthDef { Type = AuthType.Bearer, Token = " " }));
    }

    [Fact]
    public void Basic_sends_the_base64_user_and_password()
    {
        Assert.Equal([("authorization", "Basic dXNlcjpwYXNz")], Entries(new AuthDef { Type = AuthType.Basic, User = "user", Pass = "pass" }));
    }

    [Fact]
    public void An_API_key_in_a_header_becomes_a_lowercase_metadata_key()
    {
        Assert.Equal([("x-api-key", "abc")], Entries(new AuthDef { Type = AuthType.ApiKey, KeyName = "X-Api-Key", KeyValue = "{{token}}" }));
    }

    [Fact]
    public void An_OAuth2_token_uses_its_header_prefix()
    {
        var auth = new AuthDef { Type = AuthType.OAuth2, OAuth2AccessToken = "{{token}}", OAuth2HeaderPrefix = "Token" };

        Assert.Equal([("authorization", "Token abc")], Entries(auth));
    }

    [Fact]
    public void No_auth_and_inherit_with_nothing_to_inherit_send_nothing()
    {
        Assert.Equal((0, null), Count(new AuthDef { Type = AuthType.None }));
        Assert.Equal((0, null), Count(new AuthDef { Type = AuthType.Inherit }));
    }

    [Theory]
    [InlineData(AuthType.OAuth1, "OAuth 1.0 auth cannot be sent with gRPC")]
    [InlineData(AuthType.Aws, "AWS Signature auth cannot be sent with gRPC")]
    [InlineData(AuthType.Digest, "Digest auth cannot be sent with gRPC")]
    [InlineData(AuthType.Ntlm, "NTLM auth cannot be sent with gRPC")]
    [InlineData(AuthType.Hawk, "Hawk auth cannot be sent with gRPC")]
    public void Kinds_that_sign_or_negotiate_an_HTTP_request_are_refused(AuthType type, string message)
    {
        var (metadata, error) = GrpcAuth.Metadata(new AuthDef { Type = type }, Resolve);

        Assert.Empty(metadata);
        Assert.StartsWith(message, error);
    }

    [Fact]
    public void The_query_string_is_refused_for_an_API_key_and_an_OAuth2_token()
    {
        Assert.Contains("no query string", GrpcAuth.Metadata(new AuthDef { Type = AuthType.ApiKey, KeyName = "k", InQuery = true }, Resolve).Error);
        Assert.Contains("no query string", GrpcAuth.Metadata(new AuthDef { Type = AuthType.OAuth2, OAuth2AccessToken = "t", OAuth2AddTokenTo = "Query" }, Resolve).Error);
    }

    static (int, string?) Count(AuthDef auth)
    {
        var (metadata, error) = GrpcAuth.Metadata(auth, Resolve);
        return (metadata.Count, error);
    }
}
