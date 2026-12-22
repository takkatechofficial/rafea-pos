using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Common;
using Rafea.Domain.Entities;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Dtos;

namespace Rafea.Infrastructure.Services;

public static class PasswordSecurity
{
    private const int Iterations = 210_000; // Section 7: PBKDF2-HMAC-SHA512, 210,000 iterations

    public static string HashSecret(string secret)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(secret),
            salt,
            Iterations,
            HashAlgorithmName.SHA512,
            32);
        return $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool VerifySecret(string secret, string stored)
    {
        if (string.IsNullOrWhiteSpace(stored) || !stored.Contains('.')) return false;
        var parts = stored.Split('.');
        if (parts.Length != 2) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[0]);
            var expected = Convert.FromBase64String(parts[1]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(secret),
                salt,
                Iterations,
                HashAlgorithmName.SHA512,
                32);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }
}

public sealed class AuthService : IAuthService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly byte[] _signingKey;

    public AuthService(RafeaDbContext db, ITenantContext tenant, IConfiguration config)
    {
        _db = db;
        _tenant = tenant;
        var secret = config["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Jwt:Key must contain at least 32 UTF-8 bytes.");
        _signingKey = Encoding.UTF8.GetBytes(secret);
    }

    public async Task<AppResult<LoginResponseDto>> LoginAsync(LoginRequest req, CancellationToken ct = default)
    {
        if ((req.Phone?.Length ?? 0) > 32 || (req.Password?.Length ?? 0) > 256)
            return AppResult<LoginResponseDto>.Fail("INVALID_CREDENTIALS", "الرقم أو الرقم السري غلط", 401);

        var phone = new string((req.Phone ?? "").Where(char.IsAsciiDigit).ToArray());
        if (string.IsNullOrWhiteSpace(phone) || string.IsNullOrWhiteSpace(req.Password))
            return AppResult<LoginResponseDto>.Fail("INVALID_CREDENTIALS", "الرقم أو الرقم السري غلط", 401);

        var user = await _db.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role!)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission)
            .FirstOrDefaultAsync(u => u.Phone == phone, ct);

        if (user is null || !user.IsActive)
            return AppResult<LoginResponseDto>.Fail("INVALID_CREDENTIALS", "الرقم أو الرقم السري غلط", 401);

        var now = DateTimeOffset.UtcNow;
        if (user.LockoutUntil.HasValue && user.LockoutUntil.Value > now)
        {
            var secs = Math.Max(1, (int)(user.LockoutUntil.Value - now).TotalSeconds);
            return AppResult<LoginResponseDto>.Fail(
                "ACCOUNT_LOCKED",
                $"تم قفل الدخول مؤقتًا — حاول بعد {secs} ثانية",
                429);
        }

        if (!PasswordSecurity.VerifySecret(req.Password, user.PasswordHash))
        {
            user.FailedLoginAttempts += 1;
            if (user.FailedLoginAttempts >= 5)
            {
                user.LockoutUntil = now.AddSeconds(60);
                user.FailedLoginAttempts = 0;
            }
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = user.Name,
                DeviceId = req.DeviceId ?? _tenant.DeviceId,
                Action = "auth.login_failed",
                Entity = nameof(User),
                EntityId = user.Id,
                AfterJson = JsonSerializer.Serialize(new { user.Phone, user.FailedLoginAttempts, user.LockoutUntil })
            });
            await _db.SaveChangesAsync(ct);
            return AppResult<LoginResponseDto>.Fail("INVALID_CREDENTIALS", "الرقم أو الرقم السري غلط", 401);
        }

        user.FailedLoginAttempts = 0;
        user.LockoutUntil = null;
        user.LastLoginAt = now;

        var deviceId = req.DeviceId ?? _tenant.DeviceId;
        var device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device is null)
        {
            device = new Device
            {
                Id = deviceId,
                BranchId = _tenant.BranchId,
                Name = string.IsNullOrWhiteSpace(req.DeviceName) ? "كاشير 1" : req.DeviceName.Trim(),
                DeviceKey = deviceId.ToString("N")[..8].ToUpperInvariant(),
                LastSeenAt = now
            };
            _db.Devices.Add(device);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(req.DeviceName))
                device.Name = req.DeviceName.Trim();
            device.LastSeenAt = now;
        }

        var authUser = MapAuthUser(user);
        var (accessToken, expiresAt) = CreateToken(authUser, user.TenantId, device.BranchId, device.Id, TimeSpan.FromMinutes(15));
        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

        _db.RefreshTokens.Add(new RefreshTokenRecord
        {
            UserId = user.Id,
            DeviceId = device.Id,
            Token = HashRefreshToken(refreshToken),
            ExpiresAt = now.AddDays(30)
        });

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = user.Name,
            DeviceId = device.Id,
            Action = "auth.login",
            Entity = nameof(User),
            EntityId = user.Id,
            AfterJson = JsonSerializer.Serialize(new { user.Phone, authUser.RoleName, device.Name })
        });

        await _db.SaveChangesAsync(ct);

        var branch = await _db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == device.BranchId, ct);
        return AppResult<LoginResponseDto>.Ok(new LoginResponseDto(
            accessToken,
            refreshToken,
            expiresAt,
            authUser,
            device.BranchId,
            branch?.Name ?? "الفرع الرئيسي",
            device.Id,
            device.Name));
    }

    public async Task<AppResult<LoginResponseDto>> RefreshAsync(RefreshRequest req, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(req.RefreshToken) || req.DeviceId == Guid.Empty)
            return AppResult<LoginResponseDto>.Fail("REFRESH_INVALID", "انتهت الجلسة، سجل دخول من جديد", 401);

        var tokenHash = HashRefreshToken(req.RefreshToken);
        // The raw-token comparison keeps already-issued sessions working during the one-time transition.
        var rec = await _db.RefreshTokens
            .FirstOrDefaultAsync(r => (r.Token == tokenHash || r.Token == req.RefreshToken) && r.DeviceId == req.DeviceId && !r.IsRevoked, ct);

        if (rec is null || rec.ExpiresAt <= now)
            return AppResult<LoginResponseDto>.Fail("REFRESH_INVALID", "انتهت الجلسة، سجل دخول من جديد", 401);

        var user = await _db.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role!)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission)
            .FirstOrDefaultAsync(u => u.Id == rec.UserId && u.IsActive, ct);

        if (user is null)
            return AppResult<LoginResponseDto>.Fail("USER_INACTIVE", "الحساب موقوف", 401);

        var authUser = MapAuthUser(user);
        var device = await _db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == req.DeviceId, ct);
        var branchId = device != null ? device.BranchId : _tenant.BranchId;
        var (accessToken, expiresAt) = CreateToken(authUser, user.TenantId, branchId, req.DeviceId, TimeSpan.FromMinutes(15));
        var branch = await _db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId, ct);

        // Rotate refresh tokens so a previously used token cannot be replayed.
        var rotatedRefreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        rec.Token = HashRefreshToken(rotatedRefreshToken);
        rec.ExpiresAt = now.AddDays(30);
        await _db.SaveChangesAsync(ct);

        return AppResult<LoginResponseDto>.Ok(new LoginResponseDto(
            accessToken,
            rotatedRefreshToken,
            expiresAt,
            authUser,
            branch?.Id ?? _tenant.BranchId,
            branch?.Name ?? "الفرع الرئيسي",
            req.DeviceId,
            device?.Name ?? "كاشير 1"));
    }

    public async Task LogoutAsync(Guid deviceId, CancellationToken ct = default)
    {
        var tokens = await _db.RefreshTokens
            .Where(r => r.DeviceId == deviceId && !r.IsRevoked)
            .ToListAsync(ct);

        foreach (var t in tokens) t.IsRevoked = true;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<AppResult<ElevateResponseDto>> ElevateAsync(ElevatePermissionRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Permission) || string.IsNullOrWhiteSpace(req.Pin) ||
            req.Permission.Length > 120 || req.Pin.Length > 128)
            return AppResult<ElevateResponseDto>.Fail("PIN_REQUIRED", "أدخل الرقم السري للمدير", 400);

        var managers = await _db.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role!)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission)
            .Where(u => u.IsActive && u.PinHash != null)
            .ToListAsync(ct);

        User? authorizingManager = null;
        foreach (var m in managers)
        {
            var perms = m.UserRoles
                .SelectMany(ur => ur.Role?.RolePermissions ?? [])
                .Select(rp => rp.Permission?.Key)
                .Where(k => k is not null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (perms.Contains(req.Permission) && PasswordSecurity.VerifySecret(req.Pin, m.PinHash!))
            {
                authorizingManager = m;
                break;
            }
        }

        if (authorizingManager is null)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = _tenant.UserId,
                DeviceId = _tenant.DeviceId,
                Action = "auth.elevate_failed",
                Entity = "Permission",
                AfterJson = JsonSerializer.Serialize(new { req.Permission })
            });
            await _db.SaveChangesAsync(ct);
            return AppResult<ElevateResponseDto>.Fail("PIN_INVALID", "الرقم السري للمدير غلط أو لا يملك الصلاحية", 403);
        }

        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        var payload = $"{authorizingManager.Id}|{req.Permission}|{expiresAt.ToUnixTimeSeconds()}|{_tenant.UserId}|{_tenant.DeviceId}";
        var token = SignCompact(payload);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = authorizingManager.Name,
            DeviceId = _tenant.DeviceId,
            Action = "auth.elevate_granted",
            Entity = "Permission",
            EntityId = authorizingManager.Id,
            AfterJson = JsonSerializer.Serialize(new { req.Permission, GrantedBy = authorizingManager.Name, ForUser = _tenant.UserId })
        });
        await _db.SaveChangesAsync(ct);

        return AppResult<ElevateResponseDto>.Ok(new ElevateResponseDto(token, req.Permission, expiresAt));
    }

    public bool ValidateElevatedToken(string? token, string requiredPermission)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var payload = VerifyCompact(token);
        if (payload is null) return false;
        var parts = payload.Split('|');
        if (parts.Length != 5) return false;
        if (!Guid.TryParse(parts[0], out _)) return false;
        if (!string.Equals(parts[1], requiredPermission, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(parts[3], _tenant.UserId, StringComparison.Ordinal) ||
            !Guid.TryParse(parts[4], out var tokenDeviceId) || tokenDeviceId != _tenant.DeviceId)
            return false;
        if (!long.TryParse(parts[2], out var expUnix)) return false;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(expUnix) > DateTimeOffset.UtcNow;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private (string Token, DateTimeOffset ExpiresAt) CreateToken(AuthUserDto user, Guid tenantId, Guid branchId, Guid deviceId, TimeSpan ttl)
    {
        var exp = DateTimeOffset.UtcNow.Add(ttl);
        var claimsJson = JsonSerializer.Serialize(new
        {
            sub = user.Id,
            tid = tenantId,
            bid = branchId,
            name = user.Name,
            role = user.RoleName,
            dev = deviceId,
            perms = user.Permissions,
            exp = exp.ToUnixTimeSeconds()
        });
        return (SignCompact(claimsJson), exp);
    }

    private static string HashRefreshToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private string SignCompact(string payload)
    {
        var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
        using var hmac = new HMACSHA256(_signingKey);
        var sig = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(data)));
        return $"{data}.{sig}";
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

    private static AuthUserDto MapAuthUser(User user)
    {
        var role = user.UserRoles.Select(ur => ur.Role).FirstOrDefault(r => r is not null);
        var perms = user.UserRoles
            .SelectMany(ur => ur.Role?.RolePermissions ?? [])
            .Select(rp => rp.Permission?.Key)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new AuthUserDto(
            user.Id,
            user.Name,
            user.Phone,
            role?.Name ?? "Cashier",
            role?.DisplayNameAr ?? "كاشير",
            role?.MaxDiscountPercent ?? 10,
            perms);
    }
}
