using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace SnapStep.Core;

public sealed class Registration
{
    public string Host { get; init; } = $"urn:uuid:{Guid.NewGuid()}";
    public string? ClientId { get; init; }
    public string? Subject { get; init; }
    public string? Label { get; init; }
    public bool NoticeSeen { get; set; }
    public Credentials? Session { get; set; }
}

public sealed class Credentials
{
    public required string Access { get; init; }
    public required string Refresh { get; init; }
    public required string Scope { get; init; }
    public required DateTimeOffset Expires { get; init; }
}

// One active registration per local preview profile. The WPF client serializes account operations.
public sealed class ChatGptAccount(HttpClient http, Registration registration, Action<Registration> save)
{
    private const string Issuer = "https://auth.openai.com";
    private const string Resource = "https://api.openai.com/v1";
    private const string Dynamic = "dynamic_agent_client";
    private const string TokenEndpoint = Issuer + "/api/accounts/oauth/token";
    private const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
    private Registration account = registration;

    public bool Connected => account.Session != null;
    public string? AccountLabel => account.Label;
    public bool ShowNotice => Connected && !account.NoticeSeen;
    public void Acknowledge() { account.NoticeSeen = true; save(account); }

    public async Task SignInAsync(Action<Uri> openBrowser, CancellationToken ct)
    {
        var state = Random();
        var nonce = Random();
        var verifier = Random();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(3);
        var callback = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/auth/callback");
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = account.ClientId ?? Dynamic, ["ext_agent_host_id"] = account.Host,
            ["response_type"] = "code", ["resource"] = Resource, ["redirect_uri"] = callback.AbsoluteUri,
            ["scope"] = Scopes, ["state"] = state, ["nonce"] = nonce, ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        if (account.ClientId is null) fields["agent_name_hint"] = "SnapStep";
        using var query = new FormUrlEncodedContent(fields);
        openBrowser(new Uri(Issuer + "/api/accounts/authorize?" + await query.ReadAsStringAsync(ct)));

        var (client, code) = await ReceiveAsync(listener, callback, state, account.ClientId, ct);
        listener.Stop();
        using var response = await ExchangeAsync(new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = client, ["resource"] = Resource,
            ["code_verifier"] = verifier, ["code"] = code, ["redirect_uri"] = callback.AbsoluteUri
        }, ct);
        var tokens = response.RootElement;
        var session = Session(tokens);
        var keys = await http.GetStringAsync(Issuer + "/.well-known/jwks.json", ct);
        var identity = await VerifyAsync(Required(tokens, "id_token"), keys, client, nonce, account.Subject);
        ct.ThrowIfCancellationRequested();
        var next = new Registration
        {
            Host = account.Host, ClientId = client, Subject = identity.Subject, Label = identity.Email,
            NoticeSeen = account.NoticeSeen, Session = session
        };
        save(next);
        account = next;
    }

    internal static async Task<(string Subject, string Email)> VerifyAsync(string idToken, string jwks,
        string client, string nonce, string? expectedSubject)
    {
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = client,
            IgnoreTrailingSlashWhenValidatingAudience = false, RequireSignedTokens = true,
            ValidateIssuerSigningKey = true, IssuerSigningKeys = new JsonWebKeySet(jwks).GetSigningKeys(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ValidateLifetime = true, RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        });
        if (!validation.IsValid || validation.SecurityToken is not JsonWebToken jwt ||
            !jwt.TryGetPayloadValue<string>("nonce", out var observed) || observed != nonce ||
            string.IsNullOrWhiteSpace(jwt.Subject) || (expectedSubject != null && jwt.Subject != expectedSubject) ||
            (jwt.Audiences.Count() > 1 && (!jwt.TryGetPayloadValue<string>("azp", out var azp) || azp != client)))
            throw InvalidSignIn();
        return (jwt.Subject, jwt.TryGetPayloadValue<string>("email", out var email) ?
            Contract.Clean(email, 254) : "ChatGPT account");
    }

    public async Task<string> AccessAsync(CancellationToken ct)
    {
        if (account.Session is not { } saved || account.ClientId is null) throw InvalidSignIn();
        if (saved.Expires > DateTimeOffset.UtcNow.AddMinutes(2)) return saved.Access;
        using var response = await ExchangeAsync(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = account.ClientId,
            ["resource"] = Resource, ["refresh_token"] = saved.Refresh
        }, ct);
        account.Session = Session(response.RootElement, saved);
        save(account);
        return account.Session.Access;
    }

    public async Task<bool> SignOutAsync(CancellationToken ct)
    {
        var prior = account.Session;
        if (prior is null) return true;
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["token"] = prior.Refresh, ["token_type_hint"] = "refresh_token", ["client_id"] = account.ClientId!
                    });
                    using var response = await http.PostAsync(Issuer + "/api/accounts/oauth/revoke", form, ct);
                    if (response.StatusCode == HttpStatusCode.OK) return true;
                    if ((int)response.StatusCode < 500) return false;
                }
                catch (HttpRequestException) when (attempt == 0) { /* One bounded retry. */ }
                if (attempt == 0) await Task.Delay(600, ct);
            }
            return false;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return false; }
        finally { account.Session = null; save(account); }
    }

    internal static Credentials Session(JsonElement data, Credentials? prior = null)
    {
        var scope = data.TryGetProperty("scope", out var granted) ? granted.GetString() : prior?.Scope;
        var allowed = (scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!allowed.Contains("chatgpt.tokens.use.direct") || !allowed.Contains("resource.invoke") ||
            !string.Equals(Required(data, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new StudioException("plan_denied", "ChatGPT plan usage is unavailable. Check the permissions or work offline.");
        if (!data.TryGetProperty("expires_in", out var raw) || !raw.TryGetInt32(out var lifetime)
            || lifetime is < 1 or > 31_536_000) throw InvalidSignIn();
        return new()
        {
            Access = Required(data, "access_token"), Scope = scope!,
            Refresh = prior != null && !data.TryGetProperty("refresh_token", out _) ? prior.Refresh : Required(data, "refresh_token"),
            Expires = DateTimeOffset.UtcNow.AddSeconds(lifetime)
        };
    }

    private async Task<JsonDocument> ExchangeAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync(TokenEndpoint, form, ct);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500)
            throw new StudioException("temporarily_unavailable", "ChatGPT is temporarily unavailable. Try again later.");
        if (!response.IsSuccessStatusCode) throw InvalidSignIn();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
    }

    internal static (string Client, string Code) ParseCallback(Uri callback, string path, string state, string? client)
    {
        if (path.Length > 8192 || !path.StartsWith(callback.AbsolutePath + "?", StringComparison.Ordinal)
            || path.Contains('#')) throw InvalidSignIn();
        var query = HttpUtility.ParseQueryString(path[(path.IndexOf('?') + 1)..]);
        if (query.AllKeys.Any(k => k == null || query.GetValues(k)?.Length != 1) || query["state"] != state)
            throw InvalidSignIn();
        if (query["error"] != null)
            throw new StudioException("declined", "Sign-in was declined. Your local draft is available.");
        var issued = query["client_id"] ?? client;
        if (string.IsNullOrWhiteSpace(issued) || issued == Dynamic || issued.Length > 256 ||
            (client != null && client != issued) || string.IsNullOrWhiteSpace(query["code"]))
            throw InvalidSignIn();
        return (issued, query["code"]!);
    }

    // Listen only for a single, bounded GET on an ephemeral IPv4 loopback address. Never log the URL.
    private static async Task<(string Client, string Code)> ReceiveAsync(TcpListener listener, Uri callback,
        string state, string? clientId, CancellationToken ct)
    {
        using var browser = await listener.AcceptTcpClientAsync(ct);
        await using var network = browser.GetStream();
        var bytes = new byte[16_384];
        var length = 0;
        while (length < bytes.Length)
        {
            int n = await network.ReadAsync(bytes.AsMemory(length), ct);
            if (n == 0) throw InvalidSignIn();
            length += n;
            if (bytes.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var headers = Encoding.ASCII.GetString(bytes, 0, length).Split("\r\n");
        var request = headers[0].Split(' ');
        if (length == bytes.Length || request is not ["GET", _, "HTTP/1.1"] ||
            headers.Count(h => h.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) != 1 ||
            !headers.Contains($"Host: {callback.Authority}", StringComparer.OrdinalIgnoreCase))
            throw InvalidSignIn();
        await network.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\nReturn to SnapStep to check sign-in."u8.ToArray(), ct);
        return ParseCallback(callback, request[1], state, clientId);
    }

    private static string Required(JsonElement json, string key) =>
        json.TryGetProperty(key, out var value) && value.GetString() is { Length: > 0 } result ? result : throw InvalidSignIn();
    private static string Random() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    private static StudioException InvalidSignIn() => new("invalid_signin", "Could not verify the ChatGPT session. Sign in again.");
}
