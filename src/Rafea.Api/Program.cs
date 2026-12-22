using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Rafea.Domain.Entities;
using Rafea.Api.Auth;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Infrastructure;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Barcode;
using Rafea.Shared.Dtos;

static RateLimitPartition<string> IpRatePartition(HttpContext context, int permits, TimeSpan window) =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0,
            AutoReplenishment = true
        });

var builder = WebApplication.CreateBuilder(args);

// Never ship a known signing secret. Development gets an ephemeral key; production must provide one.
var signingKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(signingKey) && builder.Environment.IsDevelopment())
{
    signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    builder.Configuration["Jwt:Key"] = signingKey;
    builder.Logging.AddConsole();
}
if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
    throw new InvalidOperationException("Set Jwt:Key to a stable secret containing at least 32 UTF-8 bytes (for example via the Jwt__Key environment variable).");

if (builder.Environment.IsProduction())
{
    if (!string.Equals(builder.Configuration["Database:Provider"], "PostgreSQL", StringComparison.OrdinalIgnoreCase) ||
        string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Default")))
        throw new InvalidOperationException("Production requires Database:Provider=PostgreSQL and ConnectionStrings__Default.");
}

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 5 * 1024 * 1024 + 64 * 1024;
});


builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new()
    {
        Title = "نظام الرافع للسوبر ماركت — API",
        Version = "v1",
        Description = "واجهة برمجة التطبيقات للوحدة الأولى: الأصناف، الباركود بكاميرا الموبايل، الكاشير، والورديات."
    });
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "application/wasm",
        "application/octet-stream",
        "application/json",
        "application/javascript",
        "text/css",
        "image/svg+xml"
    });
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
if (builder.Environment.IsDevelopment() && allowedOrigins.Length == 0)
{
    allowedOrigins = new[]
    {
        "http://localhost:5173", "https://localhost:7173",
        "http://localhost:5280", "https://localhost:7280"
    };
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("RafeaCors", policy =>
    {
        if (allowedOrigins.Length > 0)
            policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod();
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("Auth", context => IpRatePartition(context, 10, TimeSpan.FromMinutes(1)));
    options.AddPolicy("SensitiveAuth", context => IpRatePartition(context, 6, TimeSpan.FromMinutes(1)));
    options.AddPolicy("PublicTracking", context => IpRatePartition(context, 10, TimeSpan.FromMinutes(1)));
    options.AddPolicy("PublicProofUpload", context => IpRatePartition(context, 5, TimeSpan.FromMinutes(1)));
    options.AddPolicy("PublicOrderCreate", context => IpRatePartition(context, 5, TimeSpan.FromMinutes(1)));
});

builder.Services.AddRafeaInfrastructure(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();

builder.Services.AddAuthentication(RafeaTokenAuthHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, RafeaTokenAuthHandler>(RafeaTokenAuthHandler.SchemeName, _ => { });

builder.Services.AddAuthorization(o =>
{
    var authPolicy = new AuthorizationPolicyBuilder()
        .AddAuthenticationSchemes(RafeaTokenAuthHandler.SchemeName)
        .RequireAuthenticatedUser()
        .Build();

    // Any endpoint without AllowAnonymous requires a valid authenticated token
    o.FallbackPolicy = authPolicy;

    void P(string name, params string[] perms) =>
        o.AddPolicy(name, p => p
            .AddAuthenticationSchemes(RafeaTokenAuthHandler.SchemeName)
            .RequireAuthenticatedUser()
            .RequireClaim("perm", perms));

    P("SalesCreate", Perm.SalesCreate);
    P("SalesDiscount", Perm.SalesDiscount);
    P("SalesVoid", Perm.SalesVoid);
    P("ReturnsCreate", Perm.ReturnsCreate);
    P("ItemsView", Perm.ItemsView);
    P("ItemsManage", Perm.ItemsManage);
    P("StockView", Perm.StockView);
    P("StockAdjust", Perm.StockAdjust);
    P("StockCount", Perm.StockCount);
    P("PurchasesManage", Perm.Purchases);
    P("SuppliersView", Perm.Suppliers);
    P("ReportsView", Perm.Reports);
    P("ProfitView", Perm.Profit);
    P("SettingsManage", Perm.Settings);
    P("AuditView", Perm.Audit);
    P("CustomersView", Perm.Customers);
    P("UsersManage", Perm.Users);
    P("OrdersManage", Perm.Orders);
    P("OrdersVerifyPay", Perm.OrdersVerify);
    P("ShiftOpen", Perm.ShiftOpen);
    P("ShiftClose", Perm.ShiftClose);
    P("ShiftFloat", Perm.ShiftFloat);
    P("ShiftViewOwn", Perm.ShiftViewOwn, Perm.ShiftViewAll);
});

var app = builder.Build();

// Global exception handler: never expose stack traces or class names in API responses
app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex) when (ex is BadHttpRequestException or System.Text.Json.JsonException)
    {
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 400;
            ctx.Response.ContentType = "application/problem+json";
            await ctx.Response.WriteAsJsonAsync(new ApiProblem(
                "https://rafea.app/errors/bad-request",
                "البيانات المرسلة غير صالحة",
                400,
                "BAD_REQUEST",
                null,
                ctx.TraceIdentifier));
        }
    }
    catch (Exception ex)
    {
        var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Rafea.Api");
        logger.LogError(ex, "Unhandled exception on {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 500;
            ctx.Response.ContentType = "application/problem+json";
            await ctx.Response.WriteAsJsonAsync(new ApiProblem(
                "https://rafea.app/errors/server-error",
                "حدث خطأ غير متوقع في الخادم",
                500,
                "INTERNAL_ERROR",
                null,
                ctx.TraceIdentifier));
        }
    }
});

// Initialize & seed database on startup (Section 7 / Appendix A + uploaded 116-item seed)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RafeaDbContext>();
    var seedDir = app.Configuration["Seed:Directory"];
    var includeDemoUsers = app.Configuration.GetValue("Seed:EnableDemoUsers", true);
    await SeedDataLoader.EnsureSeededAsync(
        db,
        seedDir,
        includeDemoUsers,
        app.Configuration["Bootstrap:OwnerPhone"],
        app.Configuration["Bootstrap:OwnerPassword"],
        app.Configuration["Bootstrap:OwnerPin"],
        app.Configuration["Bootstrap:OwnerName"]);
}

app.UseResponseCompression();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Rafea API v1"));
}

// Serve Blazor WASM static files + _framework on the same origin (enables single HTTPS tunnel + fast LAN)
var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".wasm"] = "application/wasm";
contentTypeProvider.Mappings[".dat"] = "application/octet-stream";
contentTypeProvider.Mappings[".blat"] = "application/octet-stream";
contentTypeProvider.Mappings[".dll"] = "application/octet-stream";
contentTypeProvider.Mappings[".pdb"] = "application/octet-stream";
contentTypeProvider.Mappings[".webmanifest"] = "application/manifest+json";

var webPublishRoot = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "Rafea.Web", "bin", "Release", "net8.0", "publish", "wwwroot"));
var webStaticRoot = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "Rafea.Web", "wwwroot"));
var webFrameworkRoot = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "Rafea.Web", "bin", "Debug", "net8.0", "wwwroot"));

var primaryRoot = Directory.Exists(webPublishRoot) ? webPublishRoot : webStaticRoot;
var privateProofRoot = Path.GetFullPath(app.Configuration["Storage:PrivateProofRoot"]
    ?? Path.Combine(app.Environment.ContentRootPath, "App_Data"));

static void ApplyCacheHeaders(StaticFileResponseContext ctx)
{
    var p = ctx.Context.Request.Path.Value ?? "";
    if (p.EndsWith("index.html", StringComparison.OrdinalIgnoreCase) ||
        p.EndsWith("service-worker.js", StringComparison.OrdinalIgnoreCase) ||
        p.EndsWith("service-worker-assets.js", StringComparison.OrdinalIgnoreCase) ||
        p.EndsWith("blazor.boot.json", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Context.Response.Headers["Cache-Control"] = "no-cache";
    }
    else if (p.StartsWith("/_framework/", StringComparison.OrdinalIgnoreCase) ||
             p.StartsWith("/images/", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=604800";
    }
    else
    {
        ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=3600";
    }
}


// Payment receipts may contain financial/customer data; never expose their legacy URL directly.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/proofs", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

// Baseline browser security headers, including responses served as static files.
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    ctx.Response.Headers["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";
    if (app.Environment.IsProduction() && ctx.Request.IsHttps)
        ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
    await next();
});

if (Directory.Exists(primaryRoot))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(primaryRoot),
        ContentTypeProvider = contentTypeProvider,
        OnPrepareResponse = ApplyCacheHeaders
    });
}
if (!Directory.Exists(webPublishRoot) && Directory.Exists(webFrameworkRoot))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(webFrameworkRoot),
        ContentTypeProvider = contentTypeProvider,
        OnPrepareResponse = ApplyCacheHeaders
    });
}

// Helper to map AppError to RFC ProblemDetails (Section 9 exact format)
static IResult ToProblem(AppError err, HttpContext ctx) =>
    Results.Json(
        new ApiProblem(
            Type: $"https://rafea.app/errors/{err.Code.ToLowerInvariant().Replace('_', '-')}",
            Title: err.TitleAr,
            Status: err.StatusCode,
            Code: err.Code,
            Detail: err.DetailAr,
            TraceId: ctx.TraceIdentifier),
        statusCode: err.StatusCode,
        contentType: "application/problem+json");

app.UseRouting();
app.UseCors("RafeaCors");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "rafea-api",
    time = DateTimeOffset.UtcNow
})).AllowAnonymous();

var v1 = app.MapGroup("/api/v1");

// --- Admin Users, Multi-Roles & Permissions Management ---
v1.MapGet("/admin/users", async (RafeaDbContext db, CancellationToken ct) =>
{
    var users = await db.Users
        .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role!)
                .ThenInclude(r => r.RolePermissions)
                    .ThenInclude(rp => rp.Permission!)
        .OrderBy(u => u.Name)
        .ToListAsync(ct);

    return Results.Ok(users.Select(u => new
    {
        id = u.Id,
        name = u.Name,
        phone = u.Phone,
        isActive = u.IsActive,
        lastLoginAt = u.LastLoginAt,
        roleIds = u.UserRoles.Select(ur => ur.RoleId).Distinct().ToList(),
        roles = u.UserRoles.Where(ur => ur.Role != null).Select(ur => new
        {
            id = ur.Role!.Id,
            name = ur.Role.Name,
            displayNameAr = ur.Role.DisplayNameAr
        }).ToList(),
        permissions = u.UserRoles
            .SelectMany(ur => ur.Role?.RolePermissions ?? [])
            .Where(rp => rp.Permission != null)
            .Select(rp => rp.Permission!.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList()
    }));
}).RequireAuthorization("UsersManage");

v1.MapGet("/admin/roles", async (RafeaDbContext db, CancellationToken ct) =>
{
    var roles = await db.Roles
        .Include(r => r.RolePermissions)
            .ThenInclude(rp => rp.Permission!)
        .OrderBy(r => r.Name)
        .ToListAsync(ct);

    var perms = await db.Permissions
        .OrderBy(p => p.GroupAr)
        .ThenBy(p => p.LabelAr)
        .ToListAsync(ct);

    return Results.Ok(new
    {
        roles = roles.Select(r => new
        {
            id = r.Id,
            name = r.Name,
            displayNameAr = r.DisplayNameAr,
            isSystem = r.IsSystem,
            maxDiscountPercent = r.MaxDiscountPercent,
            permissionKeys = r.RolePermissions
                .Where(rp => rp.Permission != null)
                .Select(rp => rp.Permission!.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
        }),
        permissions = perms.Select(p => new
        {
            id = p.Id,
            key = p.Key,
            labelAr = p.LabelAr,
            groupAr = p.GroupAr
        })
    });
}).RequireAuthorization("UsersManage");

v1.MapPost("/admin/users", async (AdminUserUpsertRequest req, RafeaDbContext db, ITenantContext tenant, CancellationToken ct) =>
{
    var name = (req.Name ?? "").Trim();
    var phone = new string((req.Phone ?? "").Where(char.IsAsciiDigit).ToArray());
    if (string.IsNullOrWhiteSpace(name))
        return Results.BadRequest(new { title = "اكتب اسم المستخدم" });
    if (phone.Length != 11 || !phone.StartsWith("01"))
        return Results.BadRequest(new { title = "رقم الموبايل لازم يبدأ بـ 01 ويكون 11 رقمًا" });
    if (string.IsNullOrWhiteSpace(req.Pin) || req.Pin.Trim().Length < 4)
        return Results.BadRequest(new { title = "رمز الدخول لازم يكون 4 أرقام أو أحرف على الأقل" });
    if (await db.Users.AnyAsync(u => u.Phone == phone, ct))
        return Results.BadRequest(new { title = "رقم الموبايل مسجّل لمستخدم آخر" });

    var hash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret(req.Pin.Trim());
    var user = new User
    {
        TenantId = tenant.TenantId,
        Name = name,
        Phone = phone,
        PasswordHash = hash,
        PinHash = hash,
        IsActive = req.IsActive
    };
    db.Users.Add(user);

    var validRoleIds = await db.Roles
        .Where(r => (req.RoleIds ?? new List<Guid>()).Contains(r.Id))
        .Select(r => r.Id)
        .ToListAsync(ct);

    foreach (var rid in validRoleIds.Distinct())
        db.UserRoles.Add(new UserRole { TenantId = tenant.TenantId, UserId = user.Id, RoleId = rid });

    await db.SaveChangesAsync(ct);
    return Results.Ok(new { id = user.Id, name = user.Name, phone = user.Phone, isActive = user.IsActive, roleIds = validRoleIds });
}).RequireAuthorization("UsersManage");

v1.MapPut("/admin/users/{id:guid}", async (Guid id, AdminUserUpsertRequest req, RafeaDbContext db, ITenantContext tenant, CancellationToken ct) =>
{
    var user = await db.Users.Include(u => u.UserRoles).FirstOrDefaultAsync(u => u.Id == id, ct);
    if (user is null)
        return Results.NotFound(new { title = "المستخدم غير موجود" });

    if (!string.IsNullOrWhiteSpace(req.Name))
        user.Name = req.Name.Trim();
    user.IsActive = req.IsActive;
    if (!string.IsNullOrWhiteSpace(req.Pin) && req.Pin.Trim().Length >= 4)
    {
        var hash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret(req.Pin.Trim());
        user.PasswordHash = hash;
        user.PinHash = hash;
        user.FailedLoginAttempts = 0;
        user.LockoutUntil = null;
    }

    if (req.RoleIds is not null)
    {
        var existingLinks = await db.UserRoles.Where(ur => ur.UserId == user.Id).ToListAsync(ct);
        db.UserRoles.RemoveRange(existingLinks);
        var validRoleIds = await db.Roles
            .Where(r => req.RoleIds.Contains(r.Id))
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var rid in validRoleIds.Distinct())
            db.UserRoles.Add(new UserRole { TenantId = tenant.TenantId, UserId = user.Id, RoleId = rid });
    }

    await db.SaveChangesAsync(ct);
    return Results.Ok(new { id = user.Id, name = user.Name, isActive = user.IsActive });
}).RequireAuthorization("UsersManage");

v1.MapPut("/admin/roles/{id:guid}/permissions", async (Guid id, UpdateRolePermissionsRequest req, RafeaDbContext db, ITenantContext tenant, CancellationToken ct) =>
{
    var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == id, ct);
    if (role is null)
        return Results.NotFound(new { title = "الدور غير موجود" });

    var existing = await db.RolePermissions.Where(rp => rp.RoleId == role.Id).ToListAsync(ct);
    db.RolePermissions.RemoveRange(existing);

    var keys = (req.PermissionKeys ?? new List<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var targetPerms = await db.Permissions.Where(p => keys.Contains(p.Key)).ToListAsync(ct);
    foreach (var perm in targetPerms)
        db.RolePermissions.Add(new RolePermission { TenantId = tenant.TenantId, RoleId = role.Id, PermissionId = perm.Id });

    await db.SaveChangesAsync(ct);
    return Results.Ok(new { roleId = role.Id, permissionCount = targetPerms.Count });
}).RequireAuthorization("UsersManage");

// --- Public Offers & Customer Order History ---
v1.MapGet("/public/offers", async (RafeaDbContext db, CancellationToken ct) =>
{
    var now = DateTimeOffset.UtcNow;
    var promos = await db.Promotions
        .Where(p => p.IsActive && p.EndsAt >= now)
        .OrderBy(p => p.EndsAt)
        .ToListAsync(ct);

    var coupons = await db.Coupons
        .Where(c => c.IsActive && c.EndsAt >= now && c.UsedCount < c.MaxUses)
        .OrderBy(c => c.EndsAt)
        .ToListAsync(ct);

    return Results.Ok(new
    {
        promotions = promos.Select(p => new
        {
            id = p.Id,
            name = p.Name,
            type = p.Type,
            value = p.Value,
            valueKind = p.ValueKind,
            startsAt = p.StartsAt,
            endsAt = p.EndsAt
        }),
        coupons = coupons.Select(c => new
        {
            id = c.Id,
            code = c.Code,
            discountKind = c.DiscountKind,
            value = c.Value,
            startsAt = c.StartsAt,
            endsAt = c.EndsAt
        })
    });
}).AllowAnonymous();

// Public order history by phone alone is intentionally disabled: a phone number is not proof of ownership.
// Customers must use the order code plus the phone's last four digits on /track.

// --- Auth & Manager PIN ---
v1.MapPost("/auth/login", async (LoginRequest req, IAuthService auth, HttpContext ctx, CancellationToken ct) =>
{
    var res = await auth.LoginAsync(req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).AllowAnonymous().RequireRateLimiting("Auth");

v1.MapPost("/auth/refresh", async (RefreshRequest req, IAuthService auth, HttpContext ctx, CancellationToken ct) =>
{
    var res = await auth.RefreshAsync(req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).AllowAnonymous().RequireRateLimiting("Auth");

v1.MapGet("/auth/me", (ClaimsPrincipal user) =>
{
    var perms = user.FindAll("perm").Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    return Results.Ok(new
    {
        id = user.FindFirstValue("sub"),
        name = user.FindFirstValue(ClaimTypes.Name),
        role = user.FindFirstValue(ClaimTypes.Role),
        deviceId = user.FindFirstValue("dev"),
        permissions = perms
    });
}).RequireAuthorization();

v1.MapPost("/auth/logout", async (Guid deviceId, ClaimsPrincipal user, IAuthService auth, CancellationToken ct) =>
{
    var tokenDev = user.FindFirstValue("dev");
    if (!Guid.TryParse(tokenDev, out var parsedDev))
        return Results.Forbid();

    var isAdmin = user.IsInRole("Owner") || user.IsInRole("Manager");
    if (!isAdmin && parsedDev != deviceId)
        return Results.Forbid();

    await auth.LogoutAsync(deviceId, ct);
    return Results.Ok(new { loggedOut = true });
}).RequireAuthorization();

v1.MapPost("/auth/elevate", async (ElevatePermissionRequest req, IAuthService auth, HttpContext ctx, CancellationToken ct) =>
{
    var res = await auth.ElevateAsync(req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization().RequireRateLimiting("SensitiveAuth");

// --- Categories & Price Lists ---
v1.MapGet("/categories", async (ICatalogService catalog, CancellationToken ct) =>
    Results.Ok(await catalog.GetCategoriesAsync(ct))).RequireAuthorization("ItemsView");

v1.MapGet("/price-lists", async (ICatalogService catalog, CancellationToken ct) =>
    Results.Ok(await catalog.GetPriceListsAsync(ct))).RequireAuthorization("ItemsView");

// --- Items ---
v1.MapGet("/items", async (
    string? search,
    Guid? categoryId,
    string? filter,
    int? page,
    int? pageSize,
    ICatalogService catalog,
    CancellationToken ct) =>
{
    var res = await catalog.GetItemsAsync(search, categoryId, filter, page ?? 1, pageSize ?? 30, ct);
    return Results.Ok(res);
}).RequireAuthorization("ItemsView");

v1.MapGet("/items/{id:guid}", async (Guid id, ICatalogService catalog, HttpContext ctx, CancellationToken ct) =>
{
    var item = await catalog.GetItemByIdAsync(id, ct);
    return item is null
        ? ToProblem(new AppError("ITEM_NOT_FOUND", "الصنف غير موجود", 404), ctx)
        : Results.Ok(item);
}).RequireAuthorization("ItemsView");

v1.MapGet("/items/lookup/{barcode}", async (
    string barcode,
    Guid? priceListId,
    string? scaleMode,
    int? prefixLength,
    ICatalogService catalog,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var mode = string.Equals(scaleMode, "price", StringComparison.OrdinalIgnoreCase)
        ? ScaleMode.Price
        : ScaleMode.Weight;
    var settings = new ScaleBarcodeSettings(
        PrefixLength: prefixLength ?? 1,
        PluLength: 5,
        ValueLength: 5,
        Mode: mode);

    var res = await catalog.LookupBarcodeAsync(barcode, priceListId, settings, ct);
    return res.IsSuccess
        ? Results.Ok(res.Value)
        : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ItemsView");

v1.MapPost("/items", async (CreateItemRequest req, ICatalogService catalog, HttpContext ctx, CancellationToken ct) =>
{
    var res = await catalog.CreateItemAsync(req, ct);
    return res.IsSuccess
        ? Results.Created($"/api/v1/items/{res.Value!.Id}", res.Value)
        : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ItemsManage");

v1.MapPut("/items/{id:guid}", async (Guid id, UpdateItemRequest req, ICatalogService catalog, HttpContext ctx, CancellationToken ct) =>
{
    var res = await catalog.UpdateItemAsync(id, req, ct);
    return res.IsSuccess
        ? Results.Ok(res.Value)
        : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ItemsManage");

v1.MapPatch("/items/{id:guid}/price", async (Guid id, UpdateItemPriceRequest req, ICatalogService catalog, HttpContext ctx, CancellationToken ct) =>
{
    var res = await catalog.UpdateItemPriceAsync(id, req, ct);
    return res.IsSuccess
        ? Results.Ok(res.Value)
        : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ItemsManage");

v1.MapPost("/items/{id:guid}/barcodes", async (Guid id, AddBarcodeRequest req, ICatalogService catalog, HttpContext ctx, CancellationToken ct) =>
{
    var res = await catalog.AddBarcodeAsync(id, req, ct);
    return res.IsSuccess
        ? Results.Ok(res.Value)
        : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ItemsManage");

// --- Sales & Held Sales ---
v1.MapPost("/sales", async (CreateSaleRequest req, ISaleService sales, IFloatService floatSvc, IShiftService shifts, HttpContext ctx, CancellationToken ct) =>
{
    Guid? headerKey = null;
    if (ctx.Request.Headers.TryGetValue("Idempotency-Key", out var rawKey) &&
        Guid.TryParse(rawKey.ToString(), out var parsedKey))
    {
        headerKey = parsedKey;
    }

    var res = await sales.CreateSaleAsync(req, headerKey, ct);
    if (!res.IsSuccess) return ToProblem(res.Error!, ctx);

    if (!res.Value!.WasDuplicate)
    {
        var cashPaid = res.Value.Payments
            .Where(p => string.Equals(p.Method, "Cash", StringComparison.OrdinalIgnoreCase))
            .Sum(p => p.AmountPiasters);
        if (cashPaid > 0)
        {
            var curShift = await shifts.GetCurrentShiftAsync(ct);
            if (curShift is not null)
                await floatSvc.RecordSaleCashDrawerAsync(curShift.Id, cashPaid, res.Value.ChangeDuePiasters, res.Value.Id, ct);
        }
    }

    return res.Value!.WasDuplicate
        ? Results.Ok(res.Value)
        : Results.Created($"/api/v1/sales/{res.Value.Id}", res.Value);
}).RequireAuthorization("SalesCreate");

v1.MapGet("/sales", async (DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize, ISaleService sales, CancellationToken ct) =>
{
    var res = await sales.GetSalesAsync(from, to, page ?? 1, pageSize ?? 30, ct);
    return Results.Ok(res);
}).RequireAuthorization("SalesCreate");

v1.MapGet("/sales/{id:guid}", async (Guid id, ISaleService sales, HttpContext ctx, CancellationToken ct) =>
{
    var sale = await sales.GetSaleByIdAsync(id, ct);
    return sale is null
        ? ToProblem(new AppError("SALE_NOT_FOUND", "الفاتورة غير موجودة", 404), ctx)
        : Results.Ok(sale);
}).RequireAuthorization("SalesCreate");

v1.MapPost("/sales/{id:guid}/void", async (Guid id, VoidSaleRequest req, ISaleService sales, HttpContext ctx, CancellationToken ct) =>
{
    var res = await sales.VoidSaleAsync(id, req.Reason, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("SalesVoid");

v1.MapPost("/sales/{id:guid}/whatsapp", async (Guid id, SendWhatsAppRequest req, ISaleService sales, HttpContext ctx, CancellationToken ct) =>
{
    var res = await sales.SendWhatsAppAsync(id, req.CustomerPhone, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("SalesCreate");

v1.MapGet("/held-sales", async (ISaleService sales, CancellationToken ct) =>
    Results.Ok(await sales.GetHeldSalesAsync(ct))).RequireAuthorization("SalesCreate");

v1.MapPost("/held-sales", async (HoldSaleRequest req, ISaleService sales, HttpContext ctx, CancellationToken ct) =>
{
    var res = await sales.HoldSaleAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/held-sales/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("SalesCreate");

v1.MapDelete("/held-sales/{id:guid}", async (Guid id, ISaleService sales, CancellationToken ct) =>
{
    var res = await sales.DeleteHeldSaleAsync(id, ct);
    return Results.Ok(new { deleted = res.Value });
}).RequireAuthorization("SalesCreate");

// --- Shifts ---
v1.MapGet("/shifts/current", async (IShiftService shifts, HttpContext ctx, CancellationToken ct) =>
{
    var shift = await shifts.GetCurrentShiftAsync(ct);
    return shift is null
        ? ToProblem(new AppError("SHIFT_NOT_OPEN", "لا توجد وردية مفتوحة", 404), ctx)
        : Results.Ok(shift);
}).RequireAuthorization("ShiftViewOwn");

v1.MapGet("/shifts/{id:guid}/summary", async (Guid id, IShiftService shifts, HttpContext ctx, CancellationToken ct) =>
{
    var summary = await shifts.GetShiftSummaryAsync(id, ct);
    return summary is null
        ? ToProblem(new AppError("SHIFT_NOT_FOUND", "الوردية غير موجودة", 404), ctx)
        : Results.Ok(summary);
}).RequireAuthorization("ShiftViewOwn");

v1.MapPost("/shifts/open", async (OpenShiftRequest req, IShiftService shifts, HttpContext ctx, CancellationToken ct) =>
{
    var res = await shifts.OpenShiftAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/shifts/{res.Value!.Id}/summary", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ShiftOpen");

v1.MapPost("/shifts/{id:guid}/close", async (Guid id, CloseShiftRequest req, IShiftService shifts, HttpContext ctx, CancellationToken ct) =>
{
    var res = await shifts.CloseShiftAsync(id, req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ShiftClose");

// --- Cash Denominations, Float & Change Warning (Section 4ج) ---
v1.MapGet("/denominations", async (IFloatService floatSvc, CancellationToken ct) =>
    Results.Ok(await floatSvc.GetBranchDenominationsAsync(ct))).RequireAuthorization();

v1.MapGet("/shifts/{id:guid}/float", async (Guid id, IFloatService floatSvc, HttpContext ctx, CancellationToken ct) =>
{
    var res = await floatSvc.GetShiftFloatAsync(id, ct);
    return res is null
        ? ToProblem(new AppError("SHIFT_NOT_FOUND", "الوردية غير موجودة", 404), ctx)
        : Results.Ok(res);
}).RequireAuthorization("ShiftViewOwn");

v1.MapGet("/shifts/{id:guid}/change-check", async (Guid id, long amount, IFloatService floatSvc, CancellationToken ct) =>
    Results.Ok(await floatSvc.CheckChangeAsync(id, amount, ct))).RequireAuthorization("ShiftViewOwn");

v1.MapPost("/shifts/open-with-float", async (OpenShiftWithFloatRequest req, IFloatService floatSvc, HttpContext ctx, CancellationToken ct) =>
{
    var res = await floatSvc.OpenShiftWithFloatAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/shifts/{res.Value!.Id}/summary", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ShiftOpen");

v1.MapPost("/shifts/{id:guid}/close-with-float", async (Guid id, CloseShiftWithFloatRequest req, IFloatService floatSvc, HttpContext ctx, CancellationToken ct) =>
{
    var res = await floatSvc.CloseShiftWithFloatAsync(id, req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ShiftClose");

v1.MapGet("/change-requests", async (IFloatService floatSvc, CancellationToken ct) =>
    Results.Ok(await floatSvc.GetChangeRequestsAsync(ct))).RequireAuthorization("ShiftFloat");

v1.MapPost("/change-requests", async (CreateChangeRequestDto req, IFloatService floatSvc, HttpContext ctx, CancellationToken ct) =>
{
    var res = await floatSvc.CreateChangeRequestAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/change-requests/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ShiftFloat");

v1.MapPost("/change-requests/{id:guid}/deliver", async (Guid id, IFloatService floatSvc, HttpContext ctx, CancellationToken ct) =>
{
    var res = await floatSvc.DeliverChangeRequestAsync(id, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ShiftFloat");

// --- Offline Sync ---
v1.MapGet("/sync/catalog", async (long? sinceMs, ICatalogService catalog, CancellationToken ct) =>
{
    DateTimeOffset? since = sinceMs.HasValue
        ? DateTimeOffset.FromUnixTimeMilliseconds(sinceMs.Value)
        : null;
    return Results.Ok(await catalog.GetCatalogSyncAsync(since, ct));
}).RequireAuthorization("ItemsView");

v1.MapPost("/sync/sales", async (SyncSalesRequest req, ISaleService sales, CancellationToken ct) =>
    Results.Ok(await sales.SyncSalesAsync(req, ct))).RequireAuthorization("SalesCreate");

// --- Returns (Screen 9) ---
v1.MapPost("/returns", async (CreateReturnRequest req, IReturnService retSvc, HttpContext ctx, CancellationToken ct) =>
{
    var res = await retSvc.CreateReturnAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/returns/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ReturnsCreate");

v1.MapGet("/sales/{saleId:guid}/returns", async (Guid saleId, IReturnService retSvc, CancellationToken ct) =>
    Results.Ok(await retSvc.GetReturnsBySaleAsync(saleId, ct))).RequireAuthorization("ReturnsCreate");

// --- Inventory, Batches, Wastage & Stock Counts (Phase 2) ---
v1.MapGet("/stock", async (string? filter, IInventoryService inv, CancellationToken ct) =>
    Results.Ok(await inv.GetStockLevelsAsync(filter, ct))).RequireAuthorization("StockView");

v1.MapGet("/stock/movements", async (Guid? itemId, int? take, IInventoryService inv, CancellationToken ct) =>
    Results.Ok(await inv.GetMovementsAsync(itemId, take ?? 100, ct))).RequireAuthorization("StockView");

v1.MapGet("/stock/batches", async (bool? expiringOnly, IInventoryService inv, CancellationToken ct) =>
    Results.Ok(await inv.GetBatchesAsync(expiringOnly ?? false, ct))).RequireAuthorization("StockView");

v1.MapPost("/stock/adjust", async (AdjustStockRequest req, IInventoryService inv, HttpContext ctx, CancellationToken ct) =>
{
    var res = await inv.AdjustStockAsync(req, ct);
    return res.IsSuccess ? Results.Ok(new { ok = true }) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("StockAdjust");

v1.MapPost("/stock/wastage", async (CreateWastageRequest req, IInventoryService inv, HttpContext ctx, CancellationToken ct) =>
{
    var res = await inv.RecordWastageAsync(req, ct);
    return res.IsSuccess ? Results.Ok(new { ok = true }) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("StockAdjust");

v1.MapGet("/stock/counts", async (IInventoryService inv, CancellationToken ct) =>
    Results.Ok(await inv.GetStockCountsAsync(ct))).RequireAuthorization("StockView");

v1.MapPost("/stock/counts", async (CreateStockCountRequest req, IInventoryService inv, HttpContext ctx, CancellationToken ct) =>
{
    var res = await inv.CreateStockCountAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/stock/counts/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("StockCount");

v1.MapPost("/stock/counts/{id:guid}/lines", async (Guid id, List<StockCountLineInput> lines, IInventoryService inv, HttpContext ctx, CancellationToken ct) =>
{
    var res = await inv.SubmitCountLinesAsync(id, lines, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("StockCount");

v1.MapPost("/stock/counts/{id:guid}/approve", async (Guid id, IInventoryService inv, HttpContext ctx, CancellationToken ct) =>
{
    var res = await inv.ApproveStockCountAsync(id, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("StockCount");

// --- Purchasing & Suppliers (Phase 2) ---
v1.MapGet("/suppliers", async (IPurchasingService pur, CancellationToken ct) =>
    Results.Ok(await pur.GetSuppliersAsync(ct))).RequireAuthorization("SuppliersView");

v1.MapPost("/suppliers", async (CreateSupplierRequest req, IPurchasingService pur, HttpContext ctx, CancellationToken ct) =>
{
    var res = await pur.CreateSupplierAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/suppliers/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("PurchasesManage");

v1.MapGet("/purchase-orders", async (IPurchasingService pur, CancellationToken ct) =>
    Results.Ok(await pur.GetPurchaseOrdersAsync(ct))).RequireAuthorization("PurchasesManage");

v1.MapPost("/purchase-orders", async (CreatePurchaseOrderRequest req, IPurchasingService pur, HttpContext ctx, CancellationToken ct) =>
{
    var res = await pur.CreatePurchaseOrderAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/purchase-orders/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("PurchasesManage");

v1.MapPost("/goods-receipts", async (CreateGoodsReceiptRequest req, IPurchasingService pur, HttpContext ctx, CancellationToken ct) =>
{
    var res = await pur.ReceiveGoodsAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/goods-receipts/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("PurchasesManage");

// --- Customers, Loyalty & Promotions (Phase 3) ---
v1.MapGet("/customers", async (string? search, ICustomerAndPromoService cust, CancellationToken ct) =>
    Results.Ok(await cust.GetCustomersAsync(search, ct))).RequireAuthorization("CustomersView");

v1.MapPost("/customers", async (CreateCustomerRequest req, ICustomerAndPromoService cust, HttpContext ctx, CancellationToken ct) =>
{
    var res = await cust.CreateCustomerAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/customers/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("SalesCreate");

v1.MapPost("/customers/{id:guid}/payment", async (Guid id, CustomerPaymentRequest req, ICustomerAndPromoService cust, HttpContext ctx, CancellationToken ct) =>
{
    var res = await cust.RecordCustomerPaymentAsync(id, req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("CustomersView");

v1.MapPost("/customers/{id:guid}/opt-out", async (Guid id, bool optOut, ICustomerAndPromoService cust, HttpContext ctx, CancellationToken ct) =>
{
    var res = await cust.ToggleOptOutAsync(id, optOut, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("CustomersView");

v1.MapGet("/promotions", async (ICustomerAndPromoService cust, CancellationToken ct) =>
    Results.Ok(await cust.GetPromotionsAsync(ct))).RequireAuthorization("ItemsView");

v1.MapPost("/promotions", async (CreatePromotionRequest req, ICustomerAndPromoService cust, HttpContext ctx, CancellationToken ct) =>
{
    var res = await cust.CreatePromotionAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/promotions/{res.Value!.Id}", res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("ItemsManage");

v1.MapPost("/coupons/validate", async (string code, long total, ICustomerAndPromoService cust, CancellationToken ct) =>
    Results.Ok(await cust.ValidateCouponAsync(code, total, ct))).RequireAuthorization("SalesCreate");

// --- Public Online Store (AllowAnonymous) & Admin Orders (Phase 4) ---
v1.MapGet("/settings/public", async (IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetPublicBrandingAsync(ct))).AllowAnonymous();

v1.MapGet("/public/store", async (string? search, Guid? categoryId, IOnlineOrderService online, CancellationToken ct) =>
    Results.Ok(await online.GetPublicStoreAsync(search, categoryId, ct))).AllowAnonymous();

v1.MapPost("/public/orders", async (CreateOnlineOrderRequest req, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    var res = await online.CreatePublicOrderAsync(req, ct);
    return res.IsSuccess ? Results.Created($"/api/v1/public/orders/track/{res.Value!.TrackingToken}", res.Value) : ToProblem(res.Error!, ctx);
}).AllowAnonymous().RequireRateLimiting("PublicOrderCreate");

v1.MapPost("/public/orders/{token}/proof", async (string token, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    if (!ctx.Request.HasFormContentType)
        return ToProblem(new AppError("PROOF_FILE_REQUIRED", "لازم ترفع صورة إثبات التحويل الأول", 400), ctx);

    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
        return ToProblem(new AppError("PROOF_FILE_REQUIRED", "لازم ترفع صورة إثبات التحويل الأول", 400), ctx);

    var transferRef = form["transfer_reference"].FirstOrDefault() ?? form["transferRef"].FirstOrDefault();
    Directory.CreateDirectory(privateProofRoot);

    await using var stream = file.OpenReadStream();
    var res = await online.UploadProofFileAsync(token, stream, file.FileName, file.Length, transferRef, privateProofRoot, ct);
    return res.IsSuccess
        ? Results.Ok(new { status = res.Value!.Status, uploadedAt = DateTimeOffset.UtcNow, reviewEtaHours = 24, order = res.Value })
        : ToProblem(res.Error!, ctx);
}).AllowAnonymous().RequireRateLimiting("PublicProofUpload");

v1.MapGet("/public/orders/track/{token}", async (string token, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    var ord = await online.TrackOrderAsync(token, ct);
    return ord is null ? ToProblem(new AppError("ORDER_NOT_FOUND", "مفيش طلب بالبيانات دي", 404), ctx) : Results.Ok(ord);
}).AllowAnonymous().RequireRateLimiting("PublicTracking");

v1.MapPost("/public/orders/track", async (TrackOrderByCodeRequest req, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    var ord = await online.TrackOrderByCodeAsync(req.OrderCode, req.PhoneLast4, req.OrderDate, ct);
    return ord is null
        ? ToProblem(new AppError("ORDER_NOT_FOUND", "مفيش طلب بالبيانات دي", 404), ctx)
        : Results.Ok(ord);
}).AllowAnonymous().RequireRateLimiting("PublicTracking");

v1.MapPost("/public/privacy/request", async (PrivacyActionRequest req, ICustomerAndPromoService cust, HttpContext ctx, CancellationToken ct) =>
{
    var res = await cust.ProcessPublicPrivacyRequestAsync(req, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).AllowAnonymous().RequireRateLimiting("Auth");

v1.MapGet("/orders", async (string? status, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    var orders = await online.GetOrdersAsync(status, ct);
    // Drivers receive only orders that have passed payment review and preparation.
    if (ctx.User.IsInRole("Driver"))
        orders = orders.Where(o => o.Fulfilment == "Delivery" && (o.Status is "Ready" or "OutForDelivery" or "Delivered")).ToList();
    return Results.Ok(orders);
}).RequireAuthorization("OrdersManage");

v1.MapGet("/orders/{id:guid}/proof", async (Guid id, RafeaDbContext db, HttpContext ctx, CancellationToken ct) =>
{
    if (ctx.User.IsInRole("Driver")) return (IResult)Results.Forbid();
    var order = await db.OnlineOrders.AsNoTracking()
        .Include(o => o.PaymentProofs)
        .FirstOrDefaultAsync(o => o.Id == id, ct);
    if (order is null)
        return (IResult)Results.NotFound();

    var storedPath = !string.IsNullOrWhiteSpace(order.PaymentProofPath)
        ? order.PaymentProofPath
        : order.PaymentProofs.OrderByDescending(p => p.UploadedAt).Select(p => p.FileUrl).FirstOrDefault();
    if (string.IsNullOrWhiteSpace(storedPath))
        return (IResult)Results.NotFound();

    var relativePath = storedPath.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
    if (Path.IsPathRooted(relativePath) || relativePath.Split(Path.DirectorySeparatorChar).Any(part => part == ".."))
        return (IResult)Results.NotFound();

    var roots = new[] { privateProofRoot, primaryRoot };
    foreach (var root in roots)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
        var fullRoot = Path.GetFullPath(root);
        var rootPrefix = Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!candidate.StartsWith(rootPrefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            continue;
        if (!System.IO.File.Exists(candidate)) continue;
        if (new FileInfo(candidate).Length > 5 * 1024 * 1024)
            return (IResult)Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "ملف إثبات الدفع أكبر من المسموح");

        var mime = order.PaymentProofMime;
        if (string.IsNullOrWhiteSpace(mime) || !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            if (!contentTypeProvider.TryGetContentType(candidate, out mime)) mime = "application/octet-stream";
        }
        if (!new[] { "image/jpeg", "image/png", "image/webp", "image/heic", "image/heif" }
            .Contains(mime, StringComparer.OrdinalIgnoreCase))
            return (IResult)Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "نوع إثبات الدفع غير مدعوم");

        ctx.Response.Headers["Cache-Control"] = "private, no-store";
        return (IResult)Results.File(candidate, mime);
    }

    return (IResult)Results.NotFound();
}).RequireAuthorization("OrdersManage");

v1.MapPost("/orders/{id:guid}/verify-payment", async (Guid id, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    if (ctx.User.IsInRole("Driver")) return (IResult)Results.Forbid();
    var res = await online.VerifyPaymentAsync(id, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("OrdersVerifyPay");

v1.MapPost("/orders/{id:guid}/reject", async (Guid id, RejectOrderRequest req, IOnlineOrderService online, HttpContext ctx, CancellationToken ct) =>
{
    if (ctx.User.IsInRole("Driver")) return (IResult)Results.Forbid();
    var res = await online.RejectPaymentAsync(id, req.Reason, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("OrdersManage");

v1.MapPost("/orders/{id:guid}/status", async (Guid id, string status, IOnlineOrderService online, RafeaDbContext db, HttpContext ctx, CancellationToken ct) =>
{
    var currentOrder = await db.OnlineOrders.AsNoTracking()
        .Where(o => o.Id == id)
        .Select(o => new { Status = o.Status.ToString(), o.Fulfilment })
        .FirstOrDefaultAsync(ct);
    if (currentOrder is null) return (IResult)Results.NotFound();

    if (ctx.User.IsInRole("Driver"))
    {
        var allowedForDriver = currentOrder.Fulfilment == "Delivery"
            && ((currentOrder.Status == "Ready" && status == "OutForDelivery")
                || (currentOrder.Status == "OutForDelivery" && status == "Delivered"));
        if (!allowedForDriver) return (IResult)Results.Forbid();
    }
    else if (currentOrder.Fulfilment == "Delivery"
        && currentOrder.Status == "Ready"
        && (status is "OutForDelivery" or "Delivered"))
    {
        return (IResult)Results.Problem(statusCode: StatusCodes.Status409Conflict,
            title: "طلب التوصيل لازم يستلمه الطيار من شاشة التوصيل");
    }
    var res = await online.UpdateStatusAsync(id, status, ct);
    return res.IsSuccess ? Results.Ok(res.Value) : ToProblem(res.Error!, ctx);
}).RequireAuthorization("OrdersManage");

// --- Reports, Audit & Settings (Phase 6) ---
v1.MapGet("/reports/dashboard", async (IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetDashboardAsync(ct))).RequireAuthorization("ReportsView");

v1.MapGet("/reports/sales", async (DateTimeOffset? from, DateTimeOffset? to, IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetSalesReportAsync(from, to, ct))).RequireAuthorization("ReportsView");

v1.MapGet("/reports/change", async (IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetChangeReportAsync(ct))).RequireAuthorization("ReportsView");

v1.MapGet("/audit", async (int? take, IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetAuditLogsAsync(take ?? 50, ct))).RequireAuthorization("AuditView");

v1.MapGet("/settings", async (IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetSettingsAsync(ct))).RequireAuthorization("SettingsManage");

v1.MapPut("/settings", async (StoreSettingsDto req, IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.UpdateSettingsAsync(req, ct))).RequireAuthorization("SettingsManage");

v1.MapGet("/settings/all", async (IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.GetAllSettingsAsync(ct))).RequireAuthorization("SettingsManage");

v1.MapPut("/settings/entries", async (Dictionary<string, string> updates, IReportAndAdminService rep, CancellationToken ct) =>
    Results.Ok(await rep.UpdateSettingEntriesAsync(updates, ct))).RequireAuthorization("SettingsManage");

v1.MapPost("/settings/branding/logo", async (IReportAndAdminService rep, HttpContext ctx, CancellationToken ct) =>
{
    if (!ctx.Request.HasFormContentType)
        return ToProblem(new AppError("INVALID_IMAGE", "ارفع ملف صورة PNG أو JPG", 400), ctx);

    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
        return ToProblem(new AppError("INVALID_IMAGE", "ارفع ملف صورة PNG أو JPG", 400), ctx);
    if (file.Length > 500 * 1024)
        return ToProblem(new AppError("FILE_TOO_LARGE", "حجم اللوجو لازم يكون أقل من 500 كيلوبايت", 413), ctx);

    using var ms = new MemoryStream();
    await file.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();
    var (mime, ext) = Rafea.Infrastructure.Services.CustomerOnlineReportService.DetectImageMagicBytes(bytes);
    if (mime is null)
        return ToProblem(new AppError("INVALID_IMAGE", "الملف ليس صورة صالحة", 400), ctx);

    var targetRoot = Directory.Exists(primaryRoot) ? primaryRoot : Path.Combine(app.Environment.ContentRootPath, "wwwroot");
    var dir = Path.Combine(targetRoot, "images", "brand");
    Directory.CreateDirectory(dir);
    var name = $"logo-{Guid.NewGuid():N}"[..13] + ext;
    await File.WriteAllBytesAsync(Path.Combine(dir, name), bytes, ct);
    var url = $"/images/brand/{name}";

    await rep.UpdateSettingEntriesAsync(new Dictionary<string, string> { ["brand.logo"] = url }, ct);
    return Results.Ok(new { logoUrl = url });
}).RequireAuthorization("SettingsManage");

if (Directory.Exists(primaryRoot))
{
    app.MapFallback(async ctx =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/swagger"))
        {
            ctx.Response.StatusCode = 404;
            return;
        }
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-cache";
        await ctx.Response.SendFileAsync(Path.Combine(primaryRoot, "index.html"));
    }).AllowAnonymous();
}

app.Run();

public partial class Program { }

public record AdminUserUpsertRequest(string? Name, string? Phone, string? Pin, bool IsActive, List<Guid>? RoleIds);
public record UpdateRolePermissionsRequest(List<string>? PermissionKeys);
