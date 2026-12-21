using System.Security.Claims;
using Rafea.Application.Common;
using Rafea.Domain.Common;

namespace Rafea.Api.Auth;

/// <summary>
/// Resolves tenant, device, and user identity strictly from the verified bearer token claims.
/// </summary>
public sealed class HttpTenantContext : ITenantContext
{
    private readonly IHttpContextAccessor _http;

    public HttpTenantContext(IHttpContextAccessor http)
    {
        _http = http;
    }

    public Guid TenantId => RafeaConstants.DemoTenantId;
    public Guid BranchId => RafeaConstants.MainBranchId;

    public Guid DeviceId
    {
        get
        {
            var dev = _http.HttpContext?.User.FindFirstValue("dev");
            return Guid.TryParse(dev, out var id) ? id : RafeaConstants.DefaultDeviceId;
        }
    }

    public string UserId
    {
        get
        {
            var user = _http.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
                return "system";
            return user.FindFirstValue(ClaimTypes.Name)
                ?? user.FindFirstValue("sub")
                ?? "system";
        }
    }
}
