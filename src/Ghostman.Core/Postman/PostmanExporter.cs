using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>Writes a collection as Postman Collection v2.1 JSON: folders as nested items, saved responses as examples.</summary>
public static class PostmanExporter
{
    public const string SchemaUrl = "https://schema.getpostman.com/json/collection/v2.1.0/collection.json";

    public static string Export(Collection collection)
    {
        using var stream = new MemoryStream();
        Export(collection, stream);
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    public static void Export(Collection collection, Stream stream)
    {
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        WriteCollection(w, collection);
        w.Flush();
    }

    /// <summary>Whether <paramref name="r"/> has GraphQL settings Postman v2.1 has no place for (ADR 0094); the export leaves those out.</summary>
    public static bool LosesGraphQLSettings(RequestDef r) => r.IsGraphQL &&
        (r.GraphQLFiles.Count > 0 || r.GraphQLPersisted || r.GraphQLTransport != GraphQLTransport.Auto
        || r.GraphQLSubscriptionUrl != null || r.GraphQLConnectionParams != null || r.GraphQLSchemaSource != null);

    static void WriteCollection(Utf8JsonWriter w, Collection collection)
    {
        w.WriteStartObject();
        w.WriteStartObject("info");
        w.WriteString("name", collection.Name);
        if (!string.IsNullOrEmpty(collection.Documentation)) w.WriteString("description", collection.Documentation);
        w.WriteString("schema", SchemaUrl);
        w.WriteEndObject();

        w.WriteStartArray("item");
        var layout = FolderTree.LayoutOf(collection);
        WriteLevel(w, layout, FolderTree.Root);
        w.WriteEndArray();
        WriteAuth(w, collection.Auth);
        WriteScripts(w, collection.PreRequestScript, collection.PostResponseScript);
        if (collection.Variables.Any(v => v.Key != ""))
        {
            w.WriteStartArray("variable");
            foreach (var v in collection.Variables.Where(v => v.Key != ""))
            {
                w.WriteStartObject();
                PostmanEnvironment.WriteVariable(w, v);
                if (!v.Enabled) w.WriteBoolean("disabled", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    // Folders first (in list order), then the requests directly in this level.
    static void WriteLevel(Utf8JsonWriter w, FolderTree.Layout layout, string parent)
    {
        foreach (var folder in layout.FoldersIn(parent))
        {
            w.WriteStartObject();
            w.WriteString("name", folder.Name);
            if (!string.IsNullOrEmpty(folder.Documentation)) w.WriteString("description", folder.Documentation);
            w.WriteStartArray("item");
            WriteLevel(w, layout, folder.Id);
            w.WriteEndArray();
            WriteAuth(w, folder.Auth);
            WriteScripts(w, folder.PreRequestScript, folder.PostResponseScript);
            w.WriteEndObject();
        }
        // gRPC requests have no Postman v2.1 form (ADR 0080); they are left out.
        foreach (var request in layout.RequestsIn(parent).Where(r => r.Kind == RequestKind.Http)) WriteItem(w, request);
    }

    static void WriteItem(Utf8JsonWriter w, RequestDef r)
    {
        w.WriteStartObject();
        w.WriteString("name", r.Name != "" ? r.Name : r.Url);

        w.WriteStartObject("request");
        w.WriteString("method", r.Method);
        if (!string.IsNullOrEmpty(r.Documentation)) w.WriteString("description", r.Documentation);
        WriteHeaders(w, r.Headers);
        WriteBody(w, r);
        WriteAuth(w, r.Auth);
        WriteUrl(w, r);
        w.WriteEndObject();

        w.WriteStartArray("response");
        foreach (var saved in r.SavedResponses) WriteExample(w, saved);
        w.WriteEndArray();
        WriteScripts(w, r.PreRequestScript, r.PostResponseScript);

        // The request's Settings tab (ADR 0086). Postman has no per-request timeout, so TimeoutSeconds stays behind.
        if (r.FollowRedirects != null || r.VerifyTls != null)
        {
            w.WriteStartObject("protocolProfileBehavior");
            if (r.FollowRedirects is { } follow) w.WriteBoolean("followRedirects", follow);
            if (r.VerifyTls is { } verify) w.WriteBoolean("strictSSL", verify);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    static void WriteHeaders(Utf8JsonWriter w, IEnumerable<KeyValue> headers)
    {
        w.WriteStartArray("header");
        foreach (var h in headers)
        {
            w.WriteStartObject();
            w.WriteString("key", h.Key);
            w.WriteString("value", h.Value);
            w.WriteString("type", "text");
            if (!string.IsNullOrEmpty(h.Description)) w.WriteString("description", h.Description);
            if (!h.Enabled) w.WriteBoolean("disabled", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    static void WriteBody(Utf8JsonWriter w, RequestDef r)
    {
        switch (r.BodyType)
        {
            case BodyType.UrlEncoded when r.UrlEncodedFields.Count > 0:
                w.WriteStartObject("body");
                w.WriteString("mode", "urlencoded");
                w.WriteStartArray("urlencoded");
                foreach (var f in r.UrlEncodedFields) WriteField(w, f, "text");
                w.WriteEndArray();
                w.WriteEndObject();
                break;
            case BodyType.FormData when r.FormDataFields.Count > 0:
                w.WriteStartObject("body");
                w.WriteString("mode", "formdata");
                w.WriteStartArray("formdata");
                foreach (var f in r.FormDataFields) WriteField(w, f, f.IsFile ? "file" : "text");
                w.WriteEndArray();
                w.WriteEndObject();
                break;
            case BodyType.Raw when r.Body != "":
                w.WriteStartObject("body");
                w.WriteString("mode", "raw");
                w.WriteString("raw", r.Body);
                w.WriteStartObject("options");
                w.WriteStartObject("raw");
                w.WriteString("language", r.RawLanguage.PostmanName(r.Body));
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case BodyType.GraphQL when !string.IsNullOrEmpty(r.GraphQLQuery) || !string.IsNullOrEmpty(r.GraphQLVariables):
                w.WriteStartObject("body");
                w.WriteString("mode", "graphql");
                w.WriteStartObject("graphql");
                w.WriteString("query", r.GraphQLQuery ?? "");
                w.WriteString("variables", r.GraphQLVariables ?? "");
                if (r.GraphQLOperation != null) w.WriteString("operationName", r.GraphQLOperation);
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case BodyType.Binary when !string.IsNullOrEmpty(r.BinaryFilePath):
                w.WriteStartObject("body");
                w.WriteString("mode", "file");
                w.WriteStartObject("file");
                w.WriteString("src", r.BinaryFilePath);
                w.WriteEndObject();
                w.WriteEndObject();
                break;
        }
    }

    // A file field carries its path in "src", a text field its text in "value".
    static void WriteField(Utf8JsonWriter w, KeyValue f, string type)
    {
        w.WriteStartObject();
        w.WriteString("key", f.Key);
        w.WriteString(type == "file" ? "src" : "value", f.Value);
        w.WriteString("type", type);
        if (!string.IsNullOrEmpty(f.Description)) w.WriteString("description", f.Description);
        if (!f.Enabled) w.WriteBoolean("disabled", true);
        w.WriteEndObject();
    }

    // Postman reads an item without "auth" as inheriting from its parent (ADR 0036), so No Auth is written out.
    static void WriteAuth(Utf8JsonWriter w, AuthDef? a)
    {
        if (a == null || a.Type == AuthType.Inherit) return;
        w.WriteStartObject("auth");
        switch (a.Type)
        {
            case AuthType.None:
                w.WriteString("type", "noauth");
                break;
            case AuthType.Bearer:
                w.WriteString("type", "bearer");
                WriteAuthPairs(w, "bearer", ("token", a.Token));
                break;
            case AuthType.Basic:
                w.WriteString("type", "basic");
                WriteAuthPairs(w, "basic", ("username", a.User), ("password", a.Pass));
                break;
            case AuthType.ApiKey:
                w.WriteString("type", "apikey");
                WriteAuthPairs(w, "apikey", ("key", a.KeyName), ("value", a.KeyValue), ("in", a.InQuery ? "query" : "header"));
                break;
            case AuthType.OAuth1:
                w.WriteString("type", "oauth1");
                WriteAuthPairs(w, "oauth1",
                    ("consumerKey", a.OAuth1ConsumerKey), ("consumerSecret", a.OAuth1ConsumerSecret),
                    ("token", a.OAuth1Token), ("tokenSecret", a.OAuth1TokenSecret),
                    ("signatureMethod", a.OAuth1SignatureMethod), ("timestamp", a.OAuth1Timestamp),
                    ("nonce", a.OAuth1Nonce), ("version", a.OAuth1Version), ("realm", a.OAuth1Realm),
                    ("callback", a.OAuth1CallbackUrl), ("verifier", a.OAuth1Verifier),
                    ("addParamsToHeader", a.OAuth1AddParamsToHeader ? "true" : "false"),
                    ("addEmptyParamsToSign", a.OAuth1AddEmptyParamsToSign ? "true" : "false"),
                    ("includeBodyHash", a.OAuth1IncludeBodyHash ? "true" : "false"));
                break;
            case AuthType.OAuth2:
                w.WriteString("type", "oauth2");
                WriteAuthPairs(w, "oauth2",
                    ("accessToken", a.OAuth2AccessToken), ("headerPrefix", a.OAuth2HeaderPrefix),
                    ("addTokenTo", string.Equals(a.OAuth2AddTokenTo, "Query", StringComparison.OrdinalIgnoreCase) ? "queryParams" : "header"),
                    ("grant_type", a.OAuth2GrantType), ("authUrl", a.OAuth2AuthUrl),
                    ("accessTokenUrl", a.OAuth2TokenUrl), ("clientId", a.OAuth2ClientId),
                    ("clientSecret", a.OAuth2ClientSecret), ("scope", a.OAuth2Scope),
                    ("redirect_uri", a.OAuth2RedirectUrl), ("state", a.OAuth2State),
                    ("username", a.OAuth2Username), ("password", a.OAuth2Password),
                    ("client_authentication", a.OAuth2ClientAuth), ("refreshToken", a.OAuth2RefreshToken));
                break;
            case AuthType.Digest:
                w.WriteString("type", "digest");
                WriteAuthPairs(w, "digest",
                    ("username", a.User), ("password", a.Pass), ("realm", a.DigestRealm),
                    ("nonce", a.DigestNonce), ("algorithm", a.DigestAlgorithm), ("qop", a.DigestQop),
                    ("nonceCount", a.DigestNonceCount), ("clientNonce", a.DigestClientNonce),
                    ("opaque", a.DigestOpaque),
                    ("disableRetryRequest", a.DigestDisableRetry ? "true" : "false"));
                break;
            case AuthType.Aws:
                w.WriteString("type", "awsv4");
                WriteAuthPairs(w, "awsv4",
                    ("accessKey", a.AwsAccessKey), ("secretKey", a.AwsSecretKey),
                    ("region", a.AwsRegion), ("service", a.AwsService),
                    ("sessionToken", a.AwsSessionToken),
                    ("addAuthDataToQuery", a.AwsAddToQuery ? "true" : "false"));
                break;
            case AuthType.Ntlm:
                w.WriteString("type", "ntlm");
                WriteAuthPairs(w, "ntlm",
                    ("username", a.User), ("password", a.Pass),
                    ("domain", a.NtlmDomain), ("workstation", a.NtlmWorkstation));
                break;
            case AuthType.Hawk:
                w.WriteString("type", "hawk");
                WriteAuthPairs(w, "hawk",
                    ("authId", a.HawkId), ("authKey", a.HawkKey), ("algorithm", a.HawkAlgorithm),
                    ("user", a.HawkUser), ("nonce", a.HawkNonce), ("extraData", a.HawkExt),
                    ("app", a.HawkApp), ("delegation", a.HawkDlg), ("timestamp", a.HawkTimestamp),
                    ("includePayloadHash", a.HawkIncludePayloadHash ? "true" : "false"));
                break;
        }
        w.WriteEndObject();
    }

    // Postman's "event" list: "prerequest" and "test" (post-response), the code as "exec" lines.
    static void WriteScripts(Utf8JsonWriter w, string? pre, string? post)
    {
        if (pre == null && post == null) return;
        w.WriteStartArray("event");
        foreach (var (listen, code) in new[] { ("prerequest", pre), ("test", post) })
        {
            if (code == null) continue;
            w.WriteStartObject();
            w.WriteString("listen", listen);
            w.WriteStartObject("script");
            w.WriteString("type", "text/javascript");
            w.WriteStartArray("exec");
            foreach (var line in code.Split('\n')) w.WriteStringValue(line);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    static void WriteAuthPairs(Utf8JsonWriter w, string property, params (string key, string value)[] pairs)
    {
        w.WriteStartArray(property);
        foreach (var (key, value) in pairs)
        {
            w.WriteStartObject();
            w.WriteString("key", key);
            w.WriteString("value", value);
            w.WriteString("type", "string");
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    // "raw" carries the full URL with its enabled query; "query" keeps every param including disabled ones.
    static void WriteUrl(Utf8JsonWriter w, RequestDef r)
    {
        var enabledQuery = Http.QueryParams.Format(r.Params);
        var (_, rawQuery, _) = Http.QueryParams.SplitUrl(r.Url);
        var raw = rawQuery == enabledQuery || Http.QueryParams.Mirrors(rawQuery, r.Params)
            ? r.Url
            : Http.RequestBuilder.AppendQuery(r.Url, enabledQuery);
        w.WriteStartObject("url");
        w.WriteString("raw", raw);
        if (r.Params.Count > 0)
        {
            w.WriteStartArray("query");
            foreach (var p in r.Params)
            {
                w.WriteStartObject();
                w.WriteString("key", p.Key);
                w.WriteString("value", p.Value);
                if (!string.IsNullOrEmpty(p.Description)) w.WriteString("description", p.Description);
                if (!p.Enabled) w.WriteBoolean("disabled", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (r.PathVariables.Count > 0)
        {
            w.WriteStartArray("variable");
            foreach (var p in r.PathVariables)
            {
                w.WriteStartObject();
                w.WriteString("key", p.Key);
                w.WriteString("value", p.Value);
                if (!string.IsNullOrEmpty(p.Description)) w.WriteString("description", p.Description);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    static void WriteExample(Utf8JsonWriter w, SavedResponse s)
    {
        w.WriteStartObject();
        w.WriteString("name", s.Name);
        w.WriteString("status", s.Reason);
        w.WriteNumber("code", s.Status);
        w.WriteStartArray("header");
        foreach (var line in s.Headers.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            w.WriteStartObject();
            w.WriteString("key", line[..colon].Trim());
            w.WriteString("value", line[(colon + 1)..].Trim());
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteString("body", s.Body);
        w.WriteEndObject();
    }
}
