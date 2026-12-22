namespace Rafea.Domain.Common;

public abstract class BaseEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string CreatedBy { get; set; } = "system";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string UpdatedBy { get; set; } = "system";
    public long RowVersion { get; set; } = 1;
    public bool IsDeleted { get; set; }
}

public static class RafeaConstants
{
    public static readonly Guid DemoTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid MainBranchId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid DefaultDeviceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid DefaultVatTaxRateId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid ZeroVatTaxRateId = Guid.Parse("44444444-4444-4444-4444-444444444445");
    public static readonly Guid RetailPriceListId = Guid.Parse("55555555-5555-5555-5555-555555555551");
    public static readonly Guid HalfWholesalePriceListId = Guid.Parse("55555555-5555-5555-5555-555555555552");
    public static readonly Guid WholesalePriceListId = Guid.Parse("55555555-5555-5555-5555-555555555553");
    public static readonly Guid DefaultShiftId = Guid.Parse("66666666-6666-6666-6666-666666666666");
}
