using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;

namespace Ghostman.Tests;

public class TokenScannerTests
{
    [Theory]
    [InlineData("sk_live_1234567890abcdef", "Stripe live secret key")]
    [InlineData("rk_live_1234567890abcdef", "Stripe live restricted key")]
    [InlineData("ghp_1234567890abcdef1234567890abcdef", "GitHub personal access token")]
    [InlineData("github_pat_1234567890_abcdef1234567890", "GitHub fine-grained access token")]
    [InlineData("gho_1234567890abcdef1234567890abcdef", "GitHub OAuth access token")]
    [InlineData("AKIAIOSFODNN7EXAMPLE", "AWS access key ID")]
    [InlineData("xoxb-1234567890-abcdef123456", "Slack bot token")]
    [InlineData("xoxp-1234567890-abcdef123456", "Slack user token")]
    public void Detects_WellKnown_Prefixes(string token, string expectedDesc)
    {
        var req = new RequestDef
        {
            Name = "Get Data",
            Url = $"https://api.example.com/data?key={token}"
        };

        var matches = TokenScanner.Scan(req);
        Assert.NotEmpty(matches);
        Assert.Contains(matches, m => m.Description == expectedDesc);
    }

    [Fact]
    public void Detects_Literal_Jwt_In_Header()
    {
        var jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIn0.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
        var req = new RequestDef
        {
            Name = "Auth Request",
            Url = "https://api.example.com/protected",
            Headers = new() { new KeyValue { Key = "Authorization", Value = $"Bearer {jwt}" } }
        };

        var matches = TokenScanner.Scan(req);
        Assert.Single(matches);
        Assert.Equal("JSON Web Token (JWT)", matches[0].Description);
        Assert.Equal("Header 'Authorization'", matches[0].Location);
        Assert.StartsWith("eyJh", matches[0].MaskedValue);
    }

    [Fact]
    public void Detects_Hardcoded_Bearer_Token()
    {
        var req = new RequestDef
        {
            Name = "Hardcoded Bearer",
            Url = "https://api.example.com/test",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer static-secret-token-xyz" } }
        };

        var matches = TokenScanner.Scan(req);
        Assert.Single(matches);
        Assert.Equal("Hardcoded Bearer authentication token", matches[0].Description);
        Assert.Equal("Header 'Authorization'", matches[0].Location);
    }

    [Fact]
    public void Ignores_Variable_References_In_Headers()
    {
        var req = new RequestDef
        {
            Name = "Safe Request",
            Url = "https://api.example.com/test",
            Headers = new()
            {
                new KeyValue { Key = "Authorization", Value = "Bearer {{api_token}}" },
                new KeyValue { Key = "X-API-Key", Value = "{{secret_key}}" }
            }
        };

        var matches = TokenScanner.Scan(req);
        Assert.Empty(matches);
    }

    [Fact]
    public void Detects_Pem_Private_Key_In_Body()
    {
        var pem = "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA0Y...\n-----END RSA PRIVATE KEY-----";
        var req = new RequestDef
        {
            Name = "Upload Key",
            Url = "https://api.example.com/keys",
            Body = pem
        };

        var matches = TokenScanner.Scan(req);
        Assert.Single(matches);
        Assert.Equal("PEM private key block", matches[0].Description);
        Assert.Equal("Request body", matches[0].Location);
        Assert.StartsWith("-----BEGIN RSA PRIVATE KEY-----...", matches[0].MaskedValue);
    }

    [Fact]
    public void Detects_Sensitive_Query_Parameters()
    {
        var req = new RequestDef
        {
            Name = "Query Credential",
            Url = "https://api.example.com/resource?api_key=secret-literal-token-12345"
        };

        var matches = TokenScanner.Scan(req);
        Assert.Single(matches);
        Assert.Equal("Query parameter credential", matches[0].Description);
        Assert.Equal("URL query parameter 'api_key'", matches[0].Location);
    }

    [Fact]
    public void Ignores_Variable_In_Query_Parameters()
    {
        var req = new RequestDef
        {
            Name = "Safe Query",
            Url = "https://api.example.com/resource?api_key={{my_api_key}}&token={{auth_token}}"
        };

        var matches = TokenScanner.Scan(req);
        Assert.Empty(matches);
    }

    [Fact]
    public void Detects_AuthDef_Bearer_And_ApiKey()
    {
        var req1 = new RequestDef
        {
            Name = "Bearer Auth",
            Url = "https://example.com",
            Auth = new AuthDef { Type = AuthType.Bearer, Token = "sk_live_1234567890abcdef" }
        };
        var matches1 = TokenScanner.Scan(req1);
        Assert.Single(matches1);
        Assert.Equal("Stripe live secret key", matches1[0].Description);
        Assert.Equal("Auth (Bearer token)", matches1[0].Location);

        var req2 = new RequestDef
        {
            Name = "ApiKey Auth",
            Url = "https://example.com",
            Auth = new AuthDef { Type = AuthType.ApiKey, KeyName = "X-Api-Key", KeyValue = "AKIAIOSFODNN7EXAMPLE" }
        };
        var matches2 = TokenScanner.Scan(req2);
        Assert.Single(matches2);
        Assert.Equal("AWS access key ID", matches2[0].Description);
        Assert.Equal("Auth (API key 'X-Api-Key')", matches2[0].Location);
    }

    [Fact]
    public void Ignores_AuthDef_With_Variable_References()
    {
        var req = new RequestDef
        {
            Name = "Safe Auth",
            Url = "https://example.com",
            Auth = new AuthDef { Type = AuthType.Bearer, Token = "{{vault_token}}" }
        };
        var matches = TokenScanner.Scan(req);
        Assert.Empty(matches);
    }

    [Fact]
    public void Mask_Conceals_Secret_Content()
    {
        Assert.Equal("", TokenScanner.Mask(""));
        Assert.Equal("***", TokenScanner.Mask("short"));
        Assert.Equal("sk_l...cdef", TokenScanner.Mask("sk_live_1234567890abcdef"));
        Assert.Equal("AKIA...MPLE", TokenScanner.Mask("AKIAIOSFODNN7EXAMPLE"));
        Assert.Equal("-----BEGIN PRIVATE KEY-----...", TokenScanner.Mask("-----BEGIN PRIVATE KEY-----\nMIIE..."));
    }

    [Fact]
    public void Scan_Collection_Inspects_Requests_And_NonSecret_Variables()
    {
        var col = new Collection
        {
            Name = "Stripe API",
            Variables = new()
            {
                new Variable { Key = "live_secret", Value = "sk_live_1234567890abcdef", Secret = false },
                new Variable { Key = "vault_secret", Value = "sk_live_9999999999999999", Secret = true }
            }
        };
        col.Requests.Add(new RequestDef
        {
            Name = "Charge",
            Url = "https://api.stripe.com/charges",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer sk_live_8888888888888888" } }
        });

        var matches = TokenScanner.Scan(col);
        // Should find the non-secret variable and the request header, but NOT the secret variable!
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, m => m.Location == "Collection variable 'live_secret'");
        Assert.Contains(matches, m => m.Location == "Header 'Authorization'");
        Assert.DoesNotContain(matches, m => m.Location == "Collection variable 'vault_secret'");
    }

    [Fact]
    public void Scan_ItemChange_Inspects_Payload()
    {
        var req = new RequestDef
        {
            Name = "Payload Req",
            Url = "https://example.com",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer xoxb-1234567890-abcdef123456" } }
        };
        var change = new ItemChange(req.Id, 0, req);

        var matches = TokenScanner.Scan(change);
        Assert.Single(matches);
        Assert.Equal("Slack bot token", matches[0].Description);
    }
}
