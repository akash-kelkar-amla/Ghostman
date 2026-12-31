using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Security;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

public class AuthTypesTests
{
    static RequestDef MakeRequest(AuthDef auth, string url = "https://api.example.com/v1/items?z=1&a=2", string method = "GET") =>
        new() { Method = method, Url = url, Auth = auth };

    // ---- OAuth 1.0 ----

    [Fact]
    public void OAuth1_HmacSha1_AddsAuthorizationHeaderWithExpectedParameters()
    {
        var req = MakeRequest(new AuthDef
        {
            Type = AuthType.OAuth1,
            OAuth1ConsumerKey = "dpf43f3p2l4k3l03",
            OAuth1ConsumerSecret = "kd94hf93k423kf44",
            OAuth1Token = "nnch734d00sl2jdk",
            OAuth1TokenSecret = "pfkkdhi9sl3r4s00",
            OAuth1SignatureMethod = "HMAC-SHA1",
            OAuth1Timestamp = "1191242096",
            OAuth1Nonce = "kllo9940pd9333jh",
            OAuth1Version = "1.0",
            OAuth1Realm = "Photos",
            OAuth1AddParamsToHeader = true,
        });

        using var msg = RequestBuilder.Build(req, null);
        var authHeader = msg.Headers.GetValues("Authorization").Single();

        Assert.StartsWith("OAuth ", authHeader);
        Assert.Contains("realm=\"Photos\"", authHeader);
        Assert.Contains("oauth_consumer_key=\"dpf43f3p2l4k3l03\"", authHeader);
        Assert.Contains("oauth_token=\"nnch734d00sl2jdk\"", authHeader);
        Assert.Contains("oauth_signature_method=\"HMAC-SHA1\"", authHeader);
        Assert.Contains("oauth_timestamp=\"1191242096\"", authHeader);
        Assert.Contains("oauth_nonce=\"kllo9940pd9333jh\"", authHeader);
        Assert.Contains("oauth_signature=\"", authHeader);
    }

    [Fact]
    public void OAuth1_QueryMode_AppendsOAuthParamsToQueryString()
    {
        var req = MakeRequest(new AuthDef
        {
            Type = AuthType.OAuth1,
            OAuth1ConsumerKey = "ck",
            OAuth1ConsumerSecret = "cs",
            OAuth1SignatureMethod = "PLAINTEXT",
            OAuth1Timestamp = "1700000000",
            OAuth1Nonce = "n1",
            OAuth1AddParamsToHeader = false,
        });

        using var msg = RequestBuilder.Build(req, null);
        Assert.False(msg.Headers.Contains("Authorization"));
        var query = msg.RequestUri!.Query;
        Assert.Contains("oauth_consumer_key=ck", query);
        Assert.Contains("oauth_signature_method=PLAINTEXT", query);
        Assert.Contains("oauth_signature=", query);
    }

    [Fact]
    public void OAuth1_HmacSha256_WithBodyHash_IncludesBodyHash()
    {
        var req = MakeRequest(new AuthDef
        {
            Type = AuthType.OAuth1,
            OAuth1ConsumerKey = "ck",
            OAuth1ConsumerSecret = "cs",
            OAuth1SignatureMethod = "HMAC-SHA256",
            OAuth1Timestamp = "1700000000",
            OAuth1Nonce = "n2",
            OAuth1IncludeBodyHash = true,
        }, method: "POST");
        req.Body = "{\"hello\":\"world\"}";

        using var msg = RequestBuilder.Build(req, null);
        var authHeader = msg.Headers.GetValues("Authorization").Single();
        Assert.Contains("oauth_signature_method=\"HMAC-SHA256\"", authHeader);
        Assert.Contains("oauth_body_hash=\"", authHeader);
    }

    // ---- OAuth 2.0 ----

    [Fact]
    public void OAuth2_HeaderAndQueryModes_WorkAndAvoidDoublingPrefix()
    {
        var headerReq = MakeRequest(new AuthDef
        {
            Type = AuthType.OAuth2,
            OAuth2AccessToken = "Bearer abc123",
            OAuth2HeaderPrefix = "Bearer",
            OAuth2AddTokenTo = "Header",
        });
        using var m1 = RequestBuilder.Build(headerReq, null);
        Assert.Equal("Bearer abc123", m1.Headers.GetValues("Authorization").Single());

        var queryReq = MakeRequest(new AuthDef
        {
            Type = AuthType.OAuth2,
            OAuth2AccessToken = "xyz789",
            OAuth2AddTokenTo = "Query",
        });
        using var m2 = RequestBuilder.Build(queryReq, null);
        Assert.False(m2.Headers.Contains("Authorization"));
        Assert.Contains("access_token=xyz789", m2.RequestUri!.Query);
    }

    [Theory]
    [InlineData("authorization_code")]
    [InlineData("authorization_code_with_pkce")]
    public async Task OAuth2_authorization_code_grants_say_they_are_not_supported_and_send_nothing(string grant)
    {
        var handler = new StubHandler();
        var auth = new AuthDef { Type = AuthType.OAuth2, OAuth2GrantType = grant, OAuth2TokenUrl = "https://auth.example.com/token" };

        var result = await new OAuth2TokenClientService(new HttpClient(handler)).RequestTokenAsync(auth, null);

        Assert.False(result.Success);
        Assert.Contains("not supported yet", result.Error);
        Assert.Empty(handler.Sent);
    }

    [Fact]
    public async Task OAuth2_RequestTokenAsync_ClientCredentials_ParsesToken()
    {
        using var mockHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"tok_123","token_type":"Bearer","refresh_token":"ref_1","expires_in":3600}""", Encoding.UTF8, "application/json")
        }));

        var auth = new AuthDef
        {
            Type = AuthType.OAuth2,
            OAuth2GrantType = "client_credentials",
            OAuth2TokenUrl = "https://auth.example.com/token",
            OAuth2ClientId = "cid",
            OAuth2ClientSecret = "csec",
        };

        var result = await new OAuth2TokenClientService(mockHttp).RequestTokenAsync(auth, null);
        Assert.True(result.Success);
        Assert.Equal("tok_123", result.AccessToken);
        Assert.Equal("Bearer", result.TokenType);
        Assert.Equal("ref_1", result.RefreshToken);
    }

    [Theory] // QA-071
    [InlineData("https://{{host}}/token")]
    [InlineData("{{tokenUrl}}")]
    [InlineData("login.example/token")]
    [InlineData("http://bad host/token")]
    [InlineData("ftp://login.example/token")]
    public async Task OAuth2_RequestTokenAsync_UnusableTokenUrl_ReturnsAnErrorAndSendsNothing(string tokenUrl)
    {
        var handler = new StubHandler();
        var auth = new AuthDef { Type = AuthType.OAuth2, OAuth2GrantType = "client_credentials", OAuth2TokenUrl = tokenUrl };

        var result = await new OAuth2TokenClientService(new HttpClient(handler)).RequestTokenAsync(auth, null);

        Assert.False(result.Success);
        Assert.Contains(tokenUrl, result.Error);
        Assert.Empty(handler.Sent);
    }

    [Theory] // QA-071: any reply that is not a token object used to escape the same way
    [InlineData("[]")]
    [InlineData("""{"access_token":123}""")]
    [InlineData("<html>")]
    public async Task OAuth2_RequestTokenAsync_UnexpectedReply_ReturnsAnError(string reply)
    {
        var auth = new AuthDef { Type = AuthType.OAuth2, OAuth2GrantType = "client_credentials", OAuth2TokenUrl = "https://auth.example.com/token" };

        var result = await new OAuth2TokenClientService(new HttpClient(new StubHandler(reply))).RequestTokenAsync(auth, null);

        Assert.False(result.Success);
        Assert.NotEqual("", result.Error);
    }

    // ---- Digest ----

    [Fact]
    public void Digest_Preemptive_ComputesMd5AndSha256Headers()
    {
        var req = MakeRequest(new AuthDef
        {
            Type = AuthType.Digest,
            User = "Mufasa",
            Pass = "Circle Of Life",
            DigestRealm = "testrealm@host.com",
            DigestNonce = "dcd98b7102dd2f0e8b11d0f600bfb0c093",
            DigestAlgorithm = "MD5",
            DigestQop = "auth",
            DigestNonceCount = "00000001",
            DigestClientNonce = "0a4f113b",
            DigestOpaque = "5ccc069c403ebaf9f0171e9517f40e41",
        });

        using var msg = RequestBuilder.Build(req, null);
        var header = msg.Headers.GetValues("Authorization").Single();
        Assert.StartsWith("Digest ", header);
        Assert.Contains("username=\"Mufasa\"", header);
        Assert.Contains("realm=\"testrealm@host.com\"", header);
        Assert.Contains("qop=auth", header);
        Assert.Contains("response=\"", header);
    }

    [Fact]
    public async Task Digest_ChallengeResponse_RetriesOn401()
    {
        int calls = 0;
        using var mockHttp = new HttpClient(new StubHandler(req =>
        {
            calls++;
            if (calls == 1)
            {
                var r = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                r.Headers.TryAddWithoutValidation("WWW-Authenticate", "Digest realm=\"api\", nonce=\"nonce123\", qop=\"auth\", algorithm=SHA-256");
                return r;
            }
            Assert.True(req.Headers.TryGetValues("Authorization", out var vals));
            Assert.Contains("Digest ", vals.Single());
            Assert.Contains("algorithm=SHA-256", vals.Single());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }));

        var exec = new RequestExecutor(mockHttp);
        var res = await exec.ExecuteAsync(MakeRequest(new AuthDef
        {
            Type = AuthType.Digest,
            User = "alice",
            Pass = "secret",
        }), null);

        Assert.Equal(200, res.Status);
        Assert.Equal(2, calls);
    }

    // ---- AWS Signature v4 ----

    [Fact]
    public void AwsSigV4_HeaderAndPresignedQuery_SignRequests()
    {
        var req = MakeRequest(new AuthDef
        {
            Type = AuthType.Aws,
            AwsAccessKey = "AKIAIOSFODNN7EXAMPLE",
            AwsSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            AwsRegion = "us-east-1",
            AwsService = "s3",
            AwsSessionToken = "sess-tok",
        });
        using var msg = RequestBuilder.Build(req, null);
        var authHeader = msg.Headers.GetValues("Authorization").Single();
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/", authHeader);
        Assert.Contains("/us-east-1/s3/aws4_request", authHeader);
        Assert.Contains("SignedHeaders=", authHeader);
        Assert.Contains("Signature=", authHeader);
        Assert.Equal("sess-tok", msg.Headers.GetValues("X-Amz-Security-Token").Single());

        var queryReq = MakeRequest(new AuthDef
        {
            Type = AuthType.Aws,
            AwsAccessKey = "AKIAIOSFODNN7EXAMPLE",
            AwsSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            AwsRegion = "us-west-2",
            AwsService = "execute-api",
            AwsAddToQuery = true,
        });
        using var qMsg = RequestBuilder.Build(queryReq, null);
        var q = qMsg.RequestUri!.Query;
        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", q);
        Assert.Contains("X-Amz-Signature=", q);
    }

    // ---- Hawk ----

    [Fact]
    public void Hawk_AddsHawkAuthorizationHeaderWithMacAndPayloadHash()
    {
        var req = MakeRequest(new AuthDef
        {
            Type = AuthType.Hawk,
            HawkId = "dh37fgj492je",
            HawkKey = "werxhqb98rpaxn39848xrunpaw3489ruxnpa98w4rxn",
            HawkAlgorithm = "sha256",
            HawkTimestamp = "1353832234",
            HawkNonce = "j4h3g2",
            HawkExt = "some-app-ext-data",
            HawkApp = "app1",
            HawkDlg = "dlg1",
            HawkIncludePayloadHash = true,
        }, method: "POST");
        req.Body = "Thank you for flying Hawk";

        using var msg = RequestBuilder.Build(req, null);
        var header = msg.Headers.GetValues("Authorization").Single();
        Assert.StartsWith("Hawk ", header);
        Assert.Contains("id=\"dh37fgj492je\"", header);
        Assert.Contains("ts=\"1353832234\"", header);
        Assert.Contains("nonce=\"j4h3g2\"", header);
        Assert.Contains("hash=\"", header);
        Assert.Contains("ext=\"some-app-ext-data\"", header);
        Assert.Contains("mac=\"", header);
        Assert.Contains("app=\"app1\"", header);
        Assert.Contains("dlg=\"dlg1\"", header);
    }

    // ---- Postman Round-Trip ----

    [Theory]
    [InlineData(AuthType.OAuth1)]
    [InlineData(AuthType.OAuth2)]
    [InlineData(AuthType.Digest)]
    [InlineData(AuthType.Aws)]
    [InlineData(AuthType.Ntlm)]
    [InlineData(AuthType.Hawk)]
    public void Postman_ExportAndImport_RoundTripsAllNewAuthTypesWithoutWarnings(AuthType type)
    {
        var auth = new AuthDef
        {
            Type = type,
            User = "u1",
            Pass = "p1",
            OAuth1ConsumerKey = "ck",
            OAuth1ConsumerSecret = "cs",
            OAuth1Token = "t1",
            OAuth1TokenSecret = "ts",
            OAuth2AccessToken = "at1",
            OAuth2ClientId = "cid",
            OAuth2ClientSecret = "csec",
            DigestRealm = "r1",
            DigestAlgorithm = "SHA-256",
            AwsAccessKey = "ak",
            AwsSecretKey = "sk",
            AwsRegion = "eu-west-1",
            AwsService = "s3",
            NtlmDomain = "CORP",
            NtlmWorkstation = "WS01",
            HawkId = "hid",
            HawkKey = "hkey",
            HawkAlgorithm = "sha256",
        };
        var col = new Collection
        {
            Name = "AuthTest",
            Requests = { new RequestDef { Name = "R", Url = "https://example.com", Auth = auth } },
        };

        var json = PostmanExporter.Export(col);
        var imported = PostmanImporter.Import(json);

        Assert.Empty(imported.Warnings);
        var roundTripped = imported.Collection.Requests[0].Auth;
        Assert.Equal(type, roundTripped.Type);
    }

    // ---- TokenScanner & Secrets ----

    [Fact]
    public void TokenScanner_FlagsHardcodedNewAuthSecrets_AndIgnoresVariables()
    {
        var matches = new List<TokenScanMatch>();
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.OAuth1, OAuth1ConsumerSecret = "literal-cs" }, matches);
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.OAuth2, OAuth2AccessToken = "literal-at" }, matches);
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.Aws, AwsSecretKey = "literal-sk" }, matches);
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.Hawk, HawkKey = "literal-hk" }, matches);
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.Ntlm, Pass = "literal-pw" }, matches);
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.Digest, Pass = "literal-dg" }, matches);
        Assert.Equal(6, matches.Count);

        var varMatches = new List<TokenScanMatch>();
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.OAuth2, OAuth2AccessToken = "{{token}}" }, varMatches);
        TokenScanner.ScanAuth("Req", "Auth", new AuthDef { Type = AuthType.Aws, AwsSecretKey = "{{aws_secret}}" }, varMatches);
        Assert.Empty(varMatches);
    }

    [Fact]
    public void Secrets_TransformsNewAuthSecretFields()
    {
        var root = new JsonObject
        {
            ["Collections"] = new JsonArray
            {
                new JsonObject
                {
                    ["Requests"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["Auth"] = new JsonObject
                            {
                                ["OAuth1ConsumerSecret"] = "s1",
                                ["OAuth2AccessToken"] = "s2",
                                ["AwsSecretKey"] = "s3",
                                ["HawkKey"] = "s4",
                            }
                        }
                    }
                }
            }
        };

        var count = Secrets.Transform(root, v => "enc:" + v);
        Assert.Equal(4, count);
    }
}
