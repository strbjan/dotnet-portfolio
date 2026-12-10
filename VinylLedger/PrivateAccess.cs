using System.Net;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

internal sealed record PrivateAccessSettings(string PublicHost, string Issuer, string Audience, string AllowedEmail, int Port)
{
    internal static PrivateAccessSettings? From(IConfiguration config)
    {
        const string prefix = "Vinyl:PrivateAccess:";
        var keys = new[] { "PublicHost", "Team", "Audience", "AllowedEmail", "Port" };
        if (keys.All(key => config[prefix + key] is null)) return null;

        var host = (config[prefix + "PublicHost"] ?? "").Trim().ToLowerInvariant();
        var team = (config[prefix + "Team"] ?? "").Trim().ToLowerInvariant();
        var audience = (config[prefix + "Audience"] ?? "").Trim();
        var email = (config[prefix + "AllowedEmail"] ?? "").Trim();
        var portValue = config[prefix + "Port"] ?? "5198";
        if (!host.Contains('.') || Uri.CheckHostName(host) != UriHostNameType.Dns || host.EndsWith('.')
            || team.Length is < 1 or > 63 || team[0] == '-' || team[^1] == '-'
            || team.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))
            || audience.Length != 64 || !audience.All(char.IsAsciiHexDigit)
            || email.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(email, out var address)
            || !string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(portValue, out var port) || port is < 1024 or > 65535)
        {
            throw new InvalidOperationException("Invalid private access configuration. Set PublicHost, Team, Audience, and AllowedEmail before starting.");
        }
        return new(host, $"https://{team}.cloudflareaccess.com", audience, email, port);
    }
}

internal sealed class CloudflareAccessValidator(PrivateAccessSettings settings, HttpClient client)
{
    private readonly JsonWebTokenHandler tokens = new() { MaximumTokenSizeInBytes = 8192 };
    private readonly SemaphoreSlim refreshLock = new(1, 1);
    private Snapshot snapshot = new([], DateTimeOffset.MinValue);
    private DateTimeOffset nextRefreshAt;
    private sealed record Snapshot(SecurityKey[] Keys, DateTimeOffset ValidUntil);

    internal static HttpClient NewClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(4),
        MaxResponseContentBufferSize = 64 * 1024
    };

    internal async Task<bool> IsAllowed(string? assertion, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(assertion) || assertion.Length > 8192 || !tokens.CanReadToken(assertion))
            return false;
        try
        {
            var untrusted = tokens.ReadJsonWebToken(assertion);
            if (untrusted.Alg != SecurityAlgorithms.RsaSha256 || string.IsNullOrWhiteSpace(untrusted.Kid)
                || untrusted.Kid.Length > 150 || !string.Equals(untrusted.Issuer, settings.Issuer, StringComparison.Ordinal))
                return false;

            var keys = await SigningKeys(untrusted.Kid, cancellationToken);
            if (keys.Length == 0) return false;
            var result = await tokens.ValidateTokenAsync(assertion, new TokenValidationParameters
            {
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = keys,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ValidateIssuer = true,
                ValidIssuer = settings.Issuer,
                ValidateAudience = true,
                RequireAudience = true,
                ValidAudience = settings.Audience,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            });
            return result.IsValid && string.Equals(result.ClaimsIdentity?.FindFirst("email")?.Value,
                settings.AllowedEmail, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException or HttpRequestException
            or System.Text.Json.JsonException or OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<SecurityKey[]> SigningKeys(string kid, CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref snapshot);
        var now = DateTimeOffset.UtcNow;
        if (now < current.ValidUntil && current.Keys.Any(k => k.KeyId == kid))
            return current.Keys;

        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            now = DateTimeOffset.UtcNow;
            current = Volatile.Read(ref snapshot);
            if (now < current.ValidUntil && current.Keys.Any(k => k.KeyId == kid)) return current.Keys;
            if (now < nextRefreshAt) return [];
            nextRefreshAt = now.AddSeconds(30);
            using var response = await client.GetAsync(settings.Issuer + "/cdn-cgi/access/certs", cancellationToken);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            var keys = new JsonWebKeySet(payload).GetSigningKeys().ToArray();
            if (keys.Length == 0) return [];
            Volatile.Write(ref snapshot, new(keys, now.AddMinutes(15)));
            return keys.Any(k => k.KeyId == kid) ? keys : [];
        }
        finally { refreshLock.Release(); }
    }
}
