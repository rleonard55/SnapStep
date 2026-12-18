using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SnapStep.Core;

namespace SnapStep.Tests;

public sealed class AccountTests
{
    private static readonly Uri Callback = new("http://127.0.0.1:12345/auth/callback");

    [Theory]
    [InlineData("/callback?state=s&code=a&client_id=c", null)]
    [InlineData("/auth/callback?state=bad&code=a&client_id=c", null)]
    [InlineData("/auth/callback?state=s&code=a&client_id=dynamic_agent_client", null)]
    [InlineData("/auth/callback?state=s&code=a", null)]
    [InlineData("/auth/callback?state=s&code=a&code=b&client_id=c", null)]
    [InlineData("/auth/callback?state=s&code=a&client_id=d", "c")]
    [InlineData("/auth/callback?state=s&error=access_denied", "c")]
    public void RejectsInvalidCallbacks(string path, string? client) =>
        Assert.Throws<StudioException>(() => ChatGptAccount.ParseCallback(Callback, path, "s", client));

    [Fact]
    public void ReauthorizationKeepsRegisteredClient()
    {
        var result = ChatGptAccount.ParseCallback(Callback, "/auth/callback?state=s&code=a", "s", "client");
        Assert.Equal("client", result.Client);
    }

    [Fact]
    public void IdentityAloneDoesNotGrantInference()
    {
        var body = JsonSerializer.SerializeToElement(new { scope = "openid profile email", token_type = "Bearer" });
        var failure = Assert.Throws<StudioException>(() => ChatGptAccount.Session(body));
        Assert.Equal("plan_denied", failure.Code);
    }

    private static (string Jwt, string Jwks) Sign(string nonce)
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = Guid.NewGuid().ToString("N") };
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Audience = "synthetic-client", Issuer = "https://auth.openai.com",
            Claims = new Dictionary<string, object> { ["nonce"] = nonce, ["sub"] = "training" },
            Expires = DateTime.UtcNow.AddMinutes(2),
            SigningCredentials = new(key, SecurityAlgorithms.RsaSha256)
        });
        var parameters = rsa.ExportParameters(false);
        var jwks = JsonSerializer.Serialize(new { keys = new[] { new { kty = "RSA", kid = key.KeyId,
            n = Base64Url.EncodeToString(parameters.Modulus!), e = Base64Url.EncodeToString(parameters.Exponent!) } } });
        return (token, jwks);
    }

    [Fact]
    public async Task RejectsNonceAudienceSubjectOrKeyMismatch()
    {
        var (jwt, keys) = Sign("test-nonce");
        await Assert.ThrowsAsync<StudioException>(() => ChatGptAccount.VerifyAsync(jwt, keys, "synthetic-client", "bad", null));
        await Assert.ThrowsAsync<StudioException>(() => ChatGptAccount.VerifyAsync(jwt, keys, "wrong", "test-nonce", null));
        await Assert.ThrowsAsync<StudioException>(() => ChatGptAccount.VerifyAsync(jwt, keys, "synthetic-client", "test-nonce", "different"));
        await Assert.ThrowsAsync<StudioException>(() => ChatGptAccount.VerifyAsync(jwt, Sign("test-nonce").Jwks, "synthetic-client", "test-nonce", null));
    }

    [Fact]
    public async Task LoopbackPkceTokenRotationAndRevocationUseSyntheticIdentity()
    {
        var registration = new Registration();
        string? nonce = null, challenge = null, redirect = null, jwks = null;
        var first = Guid.NewGuid().ToString("N");
        var second = Guid.NewGuid().ToString("N");
        bool revoked = false;
        using var http = new HttpClient(new SimulatedHttp(async (request, ct) =>
        {
            Assert.Equal("auth.openai.com", request.RequestUri!.Host);
            if (request.RequestUri.AbsolutePath == "/.well-known/jwks.json")
                return new(HttpStatusCode.OK) { Content = new StringContent(jwks!) };
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("synthetic-client", form["client_id"]);
            if (request.RequestUri.AbsolutePath == "/api/accounts/oauth/revoke")
            {
                Assert.Equal(second, form["token"]);
                revoked = true;
                return new(HttpStatusCode.OK);
            }
            Assert.Equal("https://api.openai.com/v1", form["resource"]);
            if (form["grant_type"] == "refresh_token")
            {
                Assert.Equal(first, form["refresh_token"]);
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    token_type = "Bearer", expires_in = 3600, access_token = second, refresh_token = second
                })) };
            }
            Assert.Equal(redirect, form["redirect_uri"]);
            Assert.Equal(challenge, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))));
            var signed = Sign(nonce!);
            jwks = signed.Jwks;
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            {
                id_token = signed.Jwt, access_token = first, refresh_token = first, expires_in = 60,
                scope = "chatgpt.tokens.use.direct resource.invoke", token_type = "Bearer"
            })) };
        }));
        var account = new ChatGptAccount(http, registration, value => registration = value);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task? simulate = null;
        await account.SignInAsync(uri =>
        {
            var query = HttpUtility.ParseQueryString(uri.Query);
            Assert.Equal("dynamic_agent_client", query["client_id"]);
            Assert.Equal(registration.Host, query["ext_agent_host_id"]);
            nonce = query["nonce"];
            challenge = query["code_challenge"];
            redirect = query["redirect_uri"];
            var callback = new Uri(redirect!);
            Assert.Equal("127.0.0.1", callback.Host);
            simulate = SimulateBrowser(callback, query["state"]!, timeout.Token);
        }, timeout.Token);
        await simulate!;
        Assert.True(account.ShowNotice);
        account.Acknowledge();
        Assert.False(account.ShowNotice);
        Assert.Equal(second, await account.AccessAsync(timeout.Token));
        Assert.True(await account.SignOutAsync(timeout.Token));
        Assert.True(revoked);
        Assert.False(account.Connected);
        Assert.Equal("synthetic-client", registration.ClientId);
    }

    private static async Task SimulateBrowser(Uri uri, string state, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, uri.Port, ct);
        var stream = client.GetStream();
        var line = $"GET /auth/callback?state={state}&client_id=synthetic-client&code=a HTTP/1.1\r\nHost: {uri.Authority}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(line), ct);
        var read = await stream.ReadAsync(new byte[1024], ct);
        Assert.True(read > 0);
    }
}
