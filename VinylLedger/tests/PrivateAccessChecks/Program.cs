using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Vinyl:PrivateAccess:PublicHost"] = "vinyl.example.com",
    ["Vinyl:PrivateAccess:Team"] = "example-team",
    ["Vinyl:PrivateAccess:Audience"] = new string('a', 64),
    ["Vinyl:PrivateAccess:AllowedEmail"] = "owner@example.com"
}).Build();
var settings = PrivateAccessSettings.From(config) ?? throw new Exception("Mode not activated");
if (PrivateAccessSettings.From(new ConfigurationBuilder().Build()) is not null)
    throw new Exception("Local mode no longer default");
try
{
    var invalid = new ConfigurationBuilder().AddInMemoryCollection(new[]
    {
        new KeyValuePair<string, string?>("Vinyl:PrivateAccess:Team", "invalid/../")
    }).Build();
    _ = PrivateAccessSettings.From(invalid);
    throw new Exception("Partial configuration should fail closed");
}
catch (InvalidOperationException) { }

using var trusted = RSA.Create(2048);
using var other = RSA.Create(2048);
var rsa = trusted.ExportParameters(false);
var jwks = JsonSerializer.Serialize(new { keys = new[]
{
    new { kty = "RSA", kid = "fixture-key", use = "sig", alg = "RS256",
        n = Base64UrlEncoder.Encode(rsa.Modulus), e = Base64UrlEncoder.Encode(rsa.Exponent) }
} });
using var client = new HttpClient(new FixtureKeys(jwks));
var access = new CloudflareAccessValidator(settings, client);
string Create(string? email = null, string? audience = null, string? issuer = null, bool expired = false, RSA? signer = null)
{
    var date = DateTime.UtcNow;
    return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Audience = audience ?? settings.Audience,
        Issuer = issuer ?? settings.Issuer,
        Claims = new Dictionary<string, object> { ["email"] = email ?? settings.AllowedEmail },
        SigningCredentials = new SigningCredentials(new RsaSecurityKey(signer ?? trusted) { KeyId = "fixture-key" }, SecurityAlgorithms.RsaSha256),
        NotBefore = date.AddMinutes(-20),
        IssuedAt = date.AddMinutes(-20),
        Expires = expired ? date.AddMinutes(-5) : date.AddMinutes(5)
    });
}
var tests = new (string Name, string? Token, bool Expected)[]
{
    ("owner", Create(), true),
    ("missing", null, false),
    ("malformed", "bad.token.value", false),
    ("other user", Create(email: "different@example.com"), false),
    ("other audience", Create(audience: "other-audience"), false),
    ("other team", Create(issuer: "https://different.cloudflareaccess.com"), false),
    ("expired", Create(expired: true), false),
    ("different signing key", Create(signer: other), false)
};
foreach (var (name, token, expected) in tests)
{
    if (await access.IsAllowed(token, CancellationToken.None) != expected)
        throw new Exception($"Access test failed: {name}");
}
Console.WriteLine("Passed 8 access cases plus disabled and incomplete configuration.");

sealed class FixtureKeys(string json) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (req.RequestUri?.AbsoluteUri != "https://example-team.cloudflareaccess.com/cdn-cgi/access/certs")
            throw new InvalidOperationException("Unexpected certificate URL");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
