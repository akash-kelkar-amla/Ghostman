using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>Pins the exact JSON of <see cref="AuthDef"/>. It is saved in data.json, synced and hashed, so a changed
/// name, order or default would make unchanged requests look edited. A new field goes at the end of its group here too.</summary>
public class AuthDefJsonTests
{
    const string DefaultJson = """{"Type":"None","Token":"","User":"","Pass":"","KeyName":"X-API-Key","KeyValue":"","InQuery":false}""";

    static readonly string FullJson = """
        {"Type":"Hawk","Token":"vToken","User":"vUser","Pass":"vPass","KeyName":"vKeyName","KeyValue":"vKeyValue","InQuery":true,
        "OAuth1ConsumerKey":"vOAuth1ConsumerKey","OAuth1ConsumerSecret":"vOAuth1ConsumerSecret","OAuth1Token":"vOAuth1Token",
        "OAuth1TokenSecret":"vOAuth1TokenSecret","OAuth1SignatureMethod":"vOAuth1SignatureMethod",
        "OAuth1Timestamp":"vOAuth1Timestamp","OAuth1Nonce":"vOAuth1Nonce","OAuth1Version":"vOAuth1Version",
        "OAuth1Realm":"vOAuth1Realm","OAuth1CallbackUrl":"vOAuth1CallbackUrl","OAuth1Verifier":"vOAuth1Verifier",
        "OAuth1AddParamsToHeader":false,"OAuth1AddEmptyParamsToSign":true,"OAuth1IncludeBodyHash":true,
        "OAuth2AccessToken":"vOAuth2AccessToken","OAuth2HeaderPrefix":"vOAuth2HeaderPrefix",
        "OAuth2AddTokenTo":"vOAuth2AddTokenTo","OAuth2GrantType":"vOAuth2GrantType","OAuth2AuthUrl":"vOAuth2AuthUrl",
        "OAuth2TokenUrl":"vOAuth2TokenUrl","OAuth2ClientId":"vOAuth2ClientId","OAuth2ClientSecret":"vOAuth2ClientSecret",
        "OAuth2Scope":"vOAuth2Scope","OAuth2RedirectUrl":"vOAuth2RedirectUrl","OAuth2State":"vOAuth2State",
        "OAuth2Username":"vOAuth2Username","OAuth2Password":"vOAuth2Password","OAuth2ClientAuth":"vOAuth2ClientAuth",
        "OAuth2RefreshToken":"vOAuth2RefreshToken","DigestRealm":"vDigestRealm","DigestNonce":"vDigestNonce",
        "DigestAlgorithm":"vDigestAlgorithm","DigestQop":"vDigestQop","DigestNonceCount":"vDigestNonceCount",
        "DigestClientNonce":"vDigestClientNonce","DigestOpaque":"vDigestOpaque","DigestDisableRetry":true,
        "AwsAccessKey":"vAwsAccessKey","AwsSecretKey":"vAwsSecretKey","AwsRegion":"vAwsRegion","AwsService":"vAwsService",
        "AwsSessionToken":"vAwsSessionToken","AwsAddToQuery":true,"NtlmDomain":"vNtlmDomain",
        "NtlmWorkstation":"vNtlmWorkstation","HawkId":"vHawkId","HawkKey":"vHawkKey","HawkAlgorithm":"vHawkAlgorithm",
        "HawkUser":"vHawkUser","HawkNonce":"vHawkNonce","HawkExt":"vHawkExt","HawkApp":"vHawkApp","HawkDlg":"vHawkDlg",
        "HawkTimestamp":"vHawkTimestamp","HawkIncludePayloadHash":true}
        """.ReplaceLineEndings("");

    /// <summary>Every field set to something other than its default.</summary>
    static AuthDef Full()
    {
        AuthDef auth = new() { Type = AuthType.Hawk }, defaults = new();
        foreach (var p in typeof(AuthDef).GetProperties())
        {
            if (p.PropertyType == typeof(string)) p.SetValue(auth, "v" + p.Name);
            else if (p.PropertyType == typeof(bool)) p.SetValue(auth, !(bool)p.GetValue(defaults)!);
        }
        return auth;
    }

    [Fact]
    public void Write_DefaultAuth_HasOnlyTheSevenOriginalFields() =>
        Assert.Equal(DefaultJson, JsonSerializer.Serialize(new AuthDef()));

    [Fact]
    public void Write_EveryFieldSet_KeepsNamesOrderAndValues() =>
        Assert.Equal(FullJson, JsonSerializer.Serialize(Full()));

    [Fact]
    public void Read_EveryFieldSet_RestoresEachOne()
    {
        var read = JsonSerializer.Deserialize<AuthDef>(FullJson)!;

        var expected = Full();
        expected.ParentAuthSummary = null; // not saved
        foreach (var p in typeof(AuthDef).GetProperties())
            Assert.Equal((p.Name, p.GetValue(expected)), (p.Name, p.GetValue(read)));
    }

    [Theory]
    [InlineData("""{"Type":"bearer","Token":"t"}""", AuthType.Bearer, "t", false)]
    [InlineData("""{"Type":3,"InQuery":"true","Token":5}""", AuthType.Basic, "", true)]
    [InlineData("""{"Type":"NoSuchType","Later":{"Token":"x"},"Token":"t"}""", AuthType.None, "t", false)]
    public void Read_OddOrNewerJson_KeepsWhatItUnderstands(string json, AuthType type, string token, bool inQuery)
    {
        var read = JsonSerializer.Deserialize<AuthDef>(json)!;

        Assert.Equal((type, token, inQuery), (read.Type, read.Token, read.InQuery));
    }
}
