using System.Security.Claims;
using Rafea.Application.Common;
using Rafea.Domain.Common;

namespace Rafea.Api.Auth;

/// <summary>
/// Resolves tenant, branch, device, and user identity strictly from verified bearer token claims
/// for authenticated requests. Never trusts TenantId or BranchId from request body or query.
/// For unauthenticated public storefront routes, uses the configured PublicStore tenant/branch.
/// </summary>
public sealed class HttpTenantContext : ITenantContext
{
    private readonly IHttpContextAccessor _http;
    private readonly Guid _publicTenantId;
    private readonly Guid _publicBranchId;

    public HttpTenantContext(IHttpContextAccessor http, IConfiguration config)
    {
        _http = http;
        _publicTenantId = Guid.TryParse(config["PublicStore:TenantId"], out var pt) ? pt : RafeaConstants.DemoTenantId;
        _publicBranchId = Guid.TryParse(config["PublicStore:BranchId"], out var pb) ? pb : RafeaConstants.MainBranchId;
    }

    public Guid TenantId
    {
        get
        {
            var user = _http.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var tid = user.FindFirstValue("tid");
                return Guid.TryParse(tid, out var id) && id != Guid.Empty ? id : Guid.Empty;
            }
            return _publicTenantId;
        }
    }

    public Guid BranchId
    {
        get
        {
            var user = _http.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var bid = user.FindFirstValue("bid");
                return Guid.TryParse(bid, out var id) && id != Guid.Empty ? id : Guid.Empty;
            }
            return _publicBranchId;
        }
    }

    public Guid DeviceId
    {
        get
        {
            var dev = _http.HttpContext?.User.FindFirstValue("dev");
            return Guid.TryParse(dev, out var id) && id != Guid.Empty ? id : RafeaConstants.DefaultDeviceId;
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
