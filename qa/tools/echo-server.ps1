<#
.SYNOPSIS
  Local HTTP server for testing Ghostman: no internet needed, and it logs exactly what it received (the ground truth for "what did the app send?").

.EXAMPLE
  pwsh qa/tools/echo-server.ps1 -Port 8765 -LogFile qa/reports/run1/artifacts/server.jsonl

.NOTES
  Endpoints (any method):
    /echo (and any unknown path)  200 JSON: method, path, query, headers, contentType, bodyText, bodyLength
    /status/{code}                responds with that status code and a small JSON body
    /delay/{ms}                   waits, then echoes (each request runs on its own thread, so slow ones do not block others)
    /redirect/{n}                 302 chain of n hops ending at /echo
    /json  /xml  /html  /text     sample bodies with the matching Content-Type
    /json-minified                one-line JSON, /json-invalid  broken JSON served as application/json
    /unicode                      JSON with accents, CJK and emoji
    /large/{kb}                   JSON array of about {kb} KB
    /gzip  /deflate               small JSON sent compressed with that Content-Encoding (always, whatever Accept-Encoding says)
    /latin1                       {"name":"José"} as ISO-8859-1 bytes with charset=iso-8859-1
    /bom                          UTF-8 byte order mark followed by {"a":"bom"}
    /bytes/{n}                    n random bytes, application/octet-stream
    /cookies/set?name=value       Set-Cookie header
    /auth/basic                   200 only for Authorization: Basic base64(user:pass), else 401
    /auth/bearer                  200 only for Authorization: Bearer secret, else 401
    /auth/apikey                  200 only with header X-API-Key: k3y or query ?api_key=k3y, else 401
    /botcheck/...                 echoes for a browser (User-Agent with "Mozilla"), else a 403 Cloudflare-style challenge (ADR 0043)
  Stop with Ctrl+C (or stop the process).
#>
param(
    [int] $Port = 8765,
    [string] $LogFile = ''
)

$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
Write-Host "echo server on http://127.0.0.1:$Port/  (log: $(if ($LogFile) { $LogFile } else { 'none' }))"

$handler = {
    param($ctx, $logFile)
    $req = $ctx.Request; $res = $ctx.Response
    $ms = [System.IO.MemoryStream]::new(); $req.InputStream.CopyTo($ms); $bytes = $ms.ToArray()
    $bodyText = [System.Text.Encoding]::UTF8.GetString($bytes)
    $headers = [ordered]@{}; foreach ($k in $req.Headers.AllKeys) { $headers[$k] = $req.Headers[$k] }
    $query = [ordered]@{}; foreach ($k in $req.QueryString.AllKeys) { if ($k) { $query[$k] = $req.QueryString[$k] } }
    $path = $req.Url.AbsolutePath
    $echo = [ordered]@{ method = $req.HttpMethod; path = $path; rawUrl = $req.RawUrl; query = $query; headers = $headers
                        contentType = $req.ContentType; bodyLength = $bytes.Length; bodyText = $bodyText }

    function Send($status, $contentType, $text, $extraHeaders = @{}) {
        $res.StatusCode = $status; $res.ContentType = $contentType
        foreach ($h in $extraHeaders.Keys) { $res.AddHeader($h, $extraHeaders[$h]) }
        $out = [System.Text.Encoding]::UTF8.GetBytes($text); $res.ContentLength64 = $out.Length
        $res.OutputStream.Write($out, 0, $out.Length)
    }
    $json = 'application/json; charset=utf-8'
    $seg = $path.Trim('/').Split('/')
    try {
        switch ($seg[0]) {
            'status'      { Send ([int]$seg[1]) $json ('{"status":' + $seg[1] + '}') }
            'delay'       { Start-Sleep -Milliseconds ([int]$seg[1]); Send 200 $json ($echo | ConvertTo-Json -Depth 5) }
            'redirect'    { $n = [int]$seg[1]; $to = if ($n -le 1) { '/echo' } else { "/redirect/$($n - 1)" }; Send 302 $json '{}' @{ Location = $to } }
            'json'        { Send 200 $json '{"users":[{"id":1,"name":"ann","tags":["a","b"],"ok":true,"score":1.50,"none":null},{"id":2,"name":"bob","tags":[],"ok":false,"score":2,"none":null}],"total":2}' }
            'json-minified' { Send 200 $json '{"a":1,"b":[1,2,3],"c":{"d":"e"}}' }
            'json-invalid'  { Send 200 $json '{"a": 1, "b": }' }
            'xml'         { Send 200 'application/xml' '<?xml version="1.0"?><root><item id="1">one</item><item id="2">two</item></root>' }
            'html'        { Send 200 'text/html' '<html><body><h1>Hello</h1></body></html>' }
            'text'        { Send 200 'text/plain' "plain text`nsecond line" }
            'unicode'     { Send 200 $json '{"name":"José Müller","city":"東京","emoji":"😀","quote":"say \"hi\""}' }
            'large'       { $kb = [int]$seg[1]; $row = '{"id":0,"name":"item","payload":"' + ('x' * 90) + '"}'; $n = [int]($kb * 1024 / $row.Length); Send 200 $json ('[' + ((1..$n | ForEach-Object { $row }) -join ',') + ']') }
            { $_ -in 'gzip', 'deflate' } {
                $ms2 = [System.IO.MemoryStream]::new()
                $z = if ($seg[0] -eq 'gzip') { [System.IO.Compression.GZipStream]::new($ms2, [System.IO.Compression.CompressionLevel]::Optimal) } else { [System.IO.Compression.ZLibStream]::new($ms2, [System.IO.Compression.CompressionLevel]::Optimal) }
                $plain = [Text.Encoding]::UTF8.GetBytes('{"msg":"hello ' + $seg[0] + '","n":[1,2,3]}'); $z.Write($plain, 0, $plain.Length); $z.Dispose()
                $b = $ms2.ToArray(); $res.ContentType = $json; $res.AddHeader('Content-Encoding', $seg[0]); $res.ContentLength64 = $b.Length; $res.OutputStream.Write($b, 0, $b.Length)
            }
            'latin1'      { $b = [Text.Encoding]::Latin1.GetBytes('{"name":"José"}'); $res.ContentType = 'application/json; charset=iso-8859-1'; $res.ContentLength64 = $b.Length; $res.OutputStream.Write($b, 0, $b.Length) }
            'bom'         { $b = [byte[]](0xEF, 0xBB, 0xBF) + [Text.Encoding]::UTF8.GetBytes('{"a":"bom"}'); $res.ContentType = 'application/json'; $res.ContentLength64 = $b.Length; $res.OutputStream.Write($b, 0, $b.Length) }
            'bytes'       { $n = [int]$seg[1]; $b = [byte[]]::new($n); [System.Random]::new(1).NextBytes($b); $res.ContentType = 'application/octet-stream'; $res.ContentLength64 = $n; $res.OutputStream.Write($b, 0, $n) }
            'cookies'     { Send 200 $json '{"set":true}' @{ 'Set-Cookie' = ($req.Url.Query.TrimStart('?') -replace '&', '; ') } }
            'auth' {
                $a = $req.Headers['Authorization']
                $ok = switch ($seg[1]) {
                    'basic'  { $a -eq 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('user:pass')) }
                    'bearer' { $a -eq 'Bearer secret' }
                    'apikey' { $req.Headers['X-API-Key'] -eq 'k3y' -or $req.QueryString['api_key'] -eq 'k3y' }
                    default  { $false }
                }
                if ($ok) { Send 200 $json ($echo | ConvertTo-Json -Depth 5) } else { Send 401 $json '{"error":"unauthorized"}' @{ 'WWW-Authenticate' = 'Basic realm="qa"' } }
            }
            'botcheck' {   # ADR 0043: challenges clients that are not a browser, like Cloudflare's managed challenge
                if ("$($req.UserAgent)" -match 'Mozilla') { Send 200 $json ($echo | ConvertTo-Json -Depth 5) }
                else { Send 403 'text/html; charset=UTF-8' '<!DOCTYPE html><html><head><title>Just a moment...</title></head><body><script>window._cf_chl_opt={cType:"managed"};</script></body></html>' @{ 'cf-mitigated' = 'challenge'; 'Server' = 'cloudflare' } }
            }
            default       { Send 200 $json ($echo | ConvertTo-Json -Depth 5) }
        }
    } catch { try { Send 500 $json ('{"error":"' + $_.Exception.Message.Replace('"', "'") + '"}') } catch { } }
    finally { $res.OutputStream.Close() }
    if ($logFile) { $line = ($echo | ConvertTo-Json -Depth 5 -Compress); [System.IO.File]::AppendAllText($logFile, ((Get-Date -Format o) + ' ' + $line + "`n")) }
}

try {
    while ($listener.IsListening) {
        $ctx = $listener.GetContext()
        Start-ThreadJob -ScriptBlock $handler -ArgumentList $ctx, $LogFile | Out-Null
        Get-Job -State Completed | Remove-Job   # keep the job list small on long runs
    }
}
finally { $listener.Stop() }
