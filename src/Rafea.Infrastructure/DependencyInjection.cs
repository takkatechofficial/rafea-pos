using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Infrastructure.Persistence;
using Rafea.Infrastructure.Services;

namespace Rafea.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddRafeaInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddScoped<ITenantContext, DefaultTenantContext>();

        var provider = configuration["Database:Provider"] ?? "Sqlite";
        var connectionString = configuration.GetConnectionString("Default");

        services.AddDbContext<RafeaDbContext>(options =>
        {
            if (string.Equals(provider, "PostgreSQL", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(connectionString))
                    throw new InvalidOperationException("PostgreSQL requires ConnectionStrings:Default.");
                options.UseNpgsql(connectionString);
            }
            else if (string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase))
            {
                var sqliteConn = string.IsNullOrWhiteSpace(connectionString)
                    ? "Data Source=rafea_dev.db"
                    : connectionString;
                options.UseSqlite(sqliteConn);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported Database:Provider '{provider}'. Use PostgreSQL or Sqlite.");
            }
        });

        services.AddScoped<ICatalogService, CatalogService>();
        services.AddScoped<ISaleService, SaleService>();
        services.AddScoped<IShiftService, ShiftService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IFloatService, FloatService>();
        services.AddScoped<ReturnAndInventoryService>();
        services.AddScoped<IReturnService>(sp => sp.GetRequiredService<ReturnAndInventoryService>());
        services.AddScoped<IInventoryService>(sp => sp.GetRequiredService<ReturnAndInventoryService>());
        services.AddScoped<IPurchasingService>(sp => sp.GetRequiredService<ReturnAndInventoryService>());
        services.AddScoped<CustomerOnlineReportService>();
        services.AddScoped<ICustomerAndPromoService>(sp => sp.GetRequiredService<CustomerOnlineReportService>());
        services.AddScoped<IOnlineOrderService>(sp => sp.GetRequiredService<CustomerOnlineReportService>());
        services.AddScoped<IReportAndAdminService>(sp => sp.GetRequiredService<CustomerOnlineReportService>());

        return services;
    }
}
