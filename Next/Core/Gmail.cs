using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Yug;

public sealed record Tokens(string Access, string Refresh, DateTimeOffset Expires);

// Google OAuth 2.0 for installed apps: browser sign-in, PKCE and a loopback redirect.
// The user signs in on Google's page; Yug never sees the password.
public static class GoogleAuth
{
    // Least privilege for what Yug does: read messages, send ones you confirm and see calendar events. No delete or archive.
    public const string Scopes = "https://www.googleapis.com/auth/gmail.readonly https://www.googleapis.com/auth/gmail.send https://www.googleapis.com/auth/calendar.events.readonly";
    const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    const string TokenUrl = "https://oauth2.googleapis.com/token";

    public sealed record Request(string Url, string Verifier, string State, string Redirect);

    public static Request Start(string clientId, int port)
    {
        string verifier = Mime.Base64Url(RandomNumberGenerator.GetBytes(48));
        string challenge = Mime.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Mime.Base64Url(RandomNumberGenerator.GetBytes(24));
        string redirect = $"http://127.0.0.1:{port}/";
        string url = AuthUrl + "?" + string.Join("&", new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["redirect_uri"] = redirect, ["response_type"] = "code", ["scope"] = Scopes,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["state"] = state,
            ["access_type"] = "offline", ["prompt"] = "consent"
        }.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
        return new(url, verifier, state, redirect);
    }

    // Waits for Google to redirect the browser back to 127.0.0.1 with the code.
    public static async Task<string> WaitForCode(TcpListener listener, string state, CancellationToken token)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            using var stream = client.GetStream();
            var buffer = new byte[8192];
            int read = await stream.ReadAsync(buffer, token);
            var line = Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
            var m = Regex.Match(line, @"^GET /\?(?<q>\S*) HTTP");
            if (!m.Success) { await Respond(stream, "Not found", token); continue; }
            var query = m.Groups["q"].Value.Split('&').Select(p => p.Split('=', 2))
                .ToDictionary(p => p[0], p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
            if (query.GetValueOrDefault("state") != state) { await Respond(stream, "This sign-in link doesn't match. Return to Yug and try again.", token); continue; }
            if (query.TryGetValue("error", out var error))
            {
                await Respond(stream, "Sign-in was cancelled. You can close this tab and return to Yug.", token);
                throw new InvalidOperationException(error == "access_denied" ? "Gmail access was not granted." : "Google sign-in failed: " + error);
            }
            await Respond(stream, "Yug is connected to Gmail. You can close this tab and return to Yug.", token);
            return query.GetValueOrDefault("code") ?? throw new InvalidOperationException("Google did not return a code.");
        }
    }

    static async Task Respond(NetworkStream stream, string message, CancellationToken token)
    {
        var html = $"<!doctype html><meta charset=utf-8><title>Yug</title><body style=\"font:16px Segoe UI;margin:40px\">{WebUtility.HtmlEncode(message)}</body>";
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, token);
        await stream.WriteAsync(body, token);
    }

    public static async Task<Tokens> Exchange(HttpClient http, string clientId, string secret, Request request, string code, CancellationToken token)
    {
        var t = await Post(http, new() { ["client_id"] = clientId, ["client_secret"] = secret, ["code"] = code,
            ["code_verifier"] = request.Verifier, ["grant_type"] = "authorization_code", ["redirect_uri"] = request.Redirect }, token);
        if (t.Refresh.Length == 0) throw new InvalidOperationException("Google did not return a refresh token. Remove Yug's access at myaccount.google.com/permissions and connect again.");
        return t;
    }

    public static async Task<Tokens> Refresh(HttpClient http, string clientId, string secret, string refresh, CancellationToken token)
    {
        var t = await Post(http, new() { ["client_id"] = clientId, ["client_secret"] = secret, ["refresh_token"] = refresh, ["grant_type"] = "refresh_token" }, token);
        return t with { Refresh = t.Refresh.Length > 0 ? t.Refresh : refresh };
    }

    public static async Task Revoke(HttpClient http, string tokenToRevoke, CancellationToken token)
    {
        using var response = await http.PostAsync("https://oauth2.googleapis.com/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = tokenToRevoke }), token);
    }

    static async Task<Tokens> Post(HttpClient http, Dictionary<string, string> form, CancellationToken token)
    {
        using var response = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(form), token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = json.RootElement;
        if (!response.IsSuccessStatusCode)
        {
            var error = root.TryGetProperty("error", out var e) ? e.GetString() : "";
            throw new InvalidOperationException(error == "invalid_grant"
                ? "Gmail access has expired or was removed. Connect Gmail again."
                : $"Google sign-in failed ({error}). Check YUG_GOOGLE_CLIENT_ID and YUG_GOOGLE_CLIENT_SECRET.");
        }
        return new(root.GetProperty("access_token").GetString()!,
            root.TryGetProperty("refresh_token", out var r) ? r.GetString() ?? "" : "",
            DateTimeOffset.UtcNow.AddSeconds(root.TryGetProperty("expires_in", out var x) ? x.GetInt32() - 60 : 3000));
    }
}

// Gmail REST API with a caller-supplied access token.
public sealed class GmailMailbox(HttpClient http, Func<CancellationToken, Task<string>> accessToken, string address) : IMailbox
{
    const string Api = "https://gmail.googleapis.com/gmail/v1/users/me/";
    public string Name => "Gmail • " + address;
    public bool IsDemo => false;

    public static async Task<string> Address(HttpClient http, string access, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + "profile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await http.SendAsync(request, token);
        Check(response);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return json.RootElement.GetProperty("emailAddress").GetString() ?? "";
    }

    async Task<JsonDocument> Call(HttpMethod method, string path, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, Api + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await accessToken(token));
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, token);
        Check(response);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
    }

    static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        throw new InvalidOperationException((int)response.StatusCode switch
        {
            401 => "Gmail sign-in expired. Connect Gmail again in Settings.",
            403 => "Gmail refused access. Check that the Gmail API is enabled and your account is a test user of your Google OAuth app.",
            429 => "Gmail is rate limiting requests. Try again in a minute.",
            _ => $"Gmail returned HTTP {(int)response.StatusCode}."
        });
    }

    public async Task<IReadOnlyList<Mail>> List(string query, int max, CancellationToken token)
    {
        using var list = await Call(HttpMethod.Get, $"messages?maxResults={max}&q={Uri.EscapeDataString(query)}", null, token);
        var result = new List<Mail>();
        if (!list.RootElement.TryGetProperty("messages", out var messages)) return result;
        foreach (var m in messages.EnumerateArray())
        {
            using var doc = await Call(HttpMethod.Get, $"messages/{m.GetProperty("id").GetString()}?format=metadata&metadataHeaders=From&metadataHeaders=To&metadataHeaders=Subject&metadataHeaders=Message-ID", null, token);
            result.Add(Parse(doc.RootElement, ""));
        }
        return result;
    }

    public async Task<Mail> Get(string id, CancellationToken token)
    {
        using var doc = await Call(HttpMethod.Get, $"messages/{Uri.EscapeDataString(id)}?format=full", null, token);
        return Parse(doc.RootElement, Text(doc.RootElement.GetProperty("payload")));
    }

    public async Task<string> Send(Draft draft, CancellationToken token)
    {
        object body = draft.ThreadId.Length > 0 ? new { raw = Mime.Build(draft), threadId = draft.ThreadId } : new { raw = Mime.Build(draft) };
        using var doc = await Call(HttpMethod.Post, "messages/send", body, token);
        // Only report success when Gmail returns the new message id.
        return doc.RootElement.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Gmail did not confirm the message was sent.");
    }

    static Mail Parse(JsonElement m, string body)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (m.GetProperty("payload").TryGetProperty("headers", out var hs))
            foreach (var h in hs.EnumerateArray()) headers[h.GetProperty("name").GetString()!] = h.GetProperty("value").GetString() ?? "";
        bool unread = m.TryGetProperty("labelIds", out var labels) && labels.EnumerateArray().Any(l => l.GetString() == "UNREAD");
        var date = m.TryGetProperty("internalDate", out var d) && long.TryParse(d.GetString(), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : DateTimeOffset.MinValue;
        return new(m.GetProperty("id").GetString()!, m.TryGetProperty("threadId", out var t) ? t.GetString() ?? "" : "",
            headers.GetValueOrDefault("From", ""), headers.GetValueOrDefault("To", ""), headers.GetValueOrDefault("Subject", "(no subject)"),
            date, WebUtility.HtmlDecode(m.TryGetProperty("snippet", out var s) ? s.GetString() ?? "" : ""), body, unread, headers.GetValueOrDefault("Message-ID", ""));
    }

    // Prefer the plain-text part; fall back to HTML with tags removed.
    static string Text(JsonElement part)
    {
        string? plain = null, html = null;
        void Walk(JsonElement p)
        {
            var type = p.TryGetProperty("mimeType", out var mt) ? mt.GetString() : "";
            if (p.TryGetProperty("body", out var b) && b.TryGetProperty("data", out var data))
            {
                var text = Encoding.UTF8.GetString(Mime.FromBase64Url(data.GetString()!));
                if (type == "text/plain") plain ??= text;
                else if (type == "text/html") html ??= text;
            }
            if (p.TryGetProperty("parts", out var parts)) foreach (var c in parts.EnumerateArray()) Walk(c);
        }
        Walk(part);
        if (plain != null) return plain.Length > 20000 ? plain[..20000] : plain;
        if (html == null) return "";
        var stripped = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase), "<[^>]+>", " "));
        stripped = Regex.Replace(stripped, @"[ \t]+", " ").Trim();
        return stripped.Length > 20000 ? stripped[..20000] : stripped;
    }
}
