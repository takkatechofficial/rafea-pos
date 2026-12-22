using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Rafea.Api.Auth;

public sealed class RafeaTokenAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "RafeaBearer";
    private readonly byte[] _signingKey;

    public RafeaTokenAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IConfiguration config)
        : base(options, logger, encoder)
    {
        var secret = config["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Jwt:Key must contain at least 32 UTF-8 bytes.");
        _signingKey = Encoding.UTF8.GetBytes(secret);
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var headerVal))
            return Task.FromResult(AuthenticateResult.NoResult());

        var authHeader = headerVal.ToString().Trim();
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AuthenticateResult.NoResult());

        var token = authHeader["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(token))
            return Task.FromResult(AuthenticateResult.Fail("EMPTY_TOKEN"));
        if (token.Length > 8192)
            return Task.FromResult(AuthenticateResult.Fail("TOKEN_TOO_LARGE"));

        var payloadJson = VerifyCompact(token);
        if (payloadJson is null)
            return Task.FromResult(AuthenticateResult.Fail("INVALID_TOKEN_SIGNATURE"));

        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("exp", out var expEl) || !expEl.TryGetInt64(out var expUnix))
                return Task.FromResult(AuthenticateResult.Fail("TOKEN_EXPIRY_REQUIRED"));
            if (DateTimeOffset.FromUnixTimeSeconds(expUnix) <= DateTimeOffset.UtcNow)
                return Task.FromResult(AuthenticateResult.Fail("TOKEN_EXPIRED"));

            if (!root.TryGetProperty("sub", out var subEl) ||
                subEl.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(subEl.GetString(), out var userId) || userId == Guid.Empty)
                return Task.FromResult(AuthenticateResult.Fail("TOKEN_SUBJECT_INVALID"));
            if (!root.TryGetProperty("dev", out var devEl) ||
                devEl.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(devEl.GetString(), out var deviceId) || deviceId == Guid.Empty)
                return Task.FromResult(AuthenticateResult.Fail("TOKEN_DEVICE_INVALID"));

            var claims = new List<Claim>
            {
                new("sub", userId.ToString()),
                new("dev", deviceId.ToString())
            };
            if (!root.TryGetProperty("tid", out var tidEl) ||
                tidEl.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(tidEl.GetString(), out var tenantId) || tenantId == Guid.Empty)
                return Task.FromResult(AuthenticateResult.Fail("TOKEN_TENANT_INVALID"));
            if (!root.TryGetProperty("bid", out var bidEl) ||
                bidEl.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(bidEl.GetString(), out var branchId) || branchId == Guid.Empty)
                return Task.FromResult(AuthenticateResult.Fail("TOKEN_BRANCH_INVALID"));
            claims.Add(new Claim("tid", tenantId.ToString()));
            claims.Add(new Claim("bid", branchId.ToString()));
            if (root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                claims.Add(new Claim(ClaimTypes.Name, nameEl.GetString() ?? ""));
            if (root.TryGetProperty("role", out var roleEl) && roleEl.ValueKind == JsonValueKind.String)
                claims.Add(new Claim(ClaimTypes.Role, roleEl.GetString() ?? ""));

            if (root.TryGetProperty("perms", out var permsEl) && permsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in permsEl.EnumerateArray())
                {
                    var key = p.GetString();
                    if (!string.IsNullOrWhiteSpace(key))
                        claims.Add(new Claim("perm", key));
                }
            }

            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
        catch
        {
            return Task.FromResult(AuthenticateResult.Fail("MALFORMED_TOKEN"));
        }
    }

    private string? VerifyCompact(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            using var hmac = new HMACSHA256(_signingKey);
            var expected = hmac.ComputeHash(Encoding.UTF8.GetBytes(parts[0]));
            var actual = Convert.FromBase64String(parts[1]);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual)) return null;
            return Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
        }
        catch
        {
            return null;
        }
    }
}
