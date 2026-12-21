using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Domain.Common;
using Rafea.Domain.Entities;

namespace Rafea.Infrastructure.Persistence;

public sealed class DefaultTenantContext : ITenantContext
{
    public Guid TenantId { get; set; } = RafeaConstants.DemoTenantId;
    public Guid BranchId { get; set; } = RafeaConstants.MainBranchId;
    public Guid DeviceId { get; set; } = RafeaConstants.DefaultDeviceId;
    public string UserId { get; set; } = "كاشير 1";
}

public class RafeaDbContext : DbContext
{
    private readonly ITenantContext _tenant;

    public RafeaDbContext(DbContextOptions<RafeaDbContext> options, ITenantContext tenant)
        : base(options)
    {
        _tenant = tenant;
    }

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<TaxRate> TaxRates => Set<TaxRate>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<ItemBarcode> ItemBarcodes => Set<ItemBarcode>();
    public DbSet<ItemUnit> ItemUnits => Set<ItemUnit>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<ItemPrice> ItemPrices => Set<ItemPrice>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<ItemBatch> ItemBatches => Set<ItemBatch>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<SalePayment> SalePayments => Set<SalePayment>();
    public DbSet<HeldSale> HeldSales => Set<HeldSale>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RefreshTokenRecord> RefreshTokens => Set<RefreshTokenRecord>();
    public DbSet<DenominationSetting> DenominationSettings => Set<DenominationSetting>();
    public DbSet<ShiftFloatLine> ShiftFloatLines => Set<ShiftFloatLine>();
    public DbSet<DrawerMovement> DrawerMovements => Set<DrawerMovement>();
    public DbSet<ChangeRequest> ChangeRequests => Set<ChangeRequest>();
    public DbSet<ChangeEvent> ChangeEvents => Set<ChangeEvent>();
    public DbSet<SaleReturn> SaleReturns => Set<SaleReturn>();
    public DbSet<SaleReturnLine> SaleReturnLines => Set<SaleReturnLine>();
    public DbSet<StockCount> StockCounts => Set<StockCount>();
    public DbSet<StockCountLine> StockCountLines => Set<StockCountLine>();
    public DbSet<Wastage> Wastages => Set<Wastage>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerLedger> CustomerLedgers => Set<CustomerLedger>();
    public DbSet<LoyaltyTransaction> LoyaltyTransactions => Set<LoyaltyTransaction>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<DeliveryZone> DeliveryZones => Set<DeliveryZone>();
    public DbSet<OnlineOrder> OnlineOrders => Set<OnlineOrder>();
    public DbSet<OnlineOrderLine> OnlineOrderLines => Set<OnlineOrderLine>();
    public DbSet<PaymentProof> PaymentProofs => Set<PaymentProof>();
    public DbSet<OrderStatusHistory> OrderStatusHistories => Set<OrderStatusHistory>();
    public DbSet<StoreSetting> StoreSettings => Set<StoreSetting>();
    public DbSet<WhatsAppMessage> WhatsAppMessages => Set<WhatsAppMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        var tenantId = _tenant.TenantId;

        // Global tenant + soft delete filters (Section 7 & 8)
        b.Entity<Tenant>().HasQueryFilter(x => !x.IsDeleted);
        b.Entity<Branch>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Device>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<TaxRate>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Category>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Item>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ItemBarcode>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ItemUnit>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<PriceList>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ItemPrice>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<StockLevel>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ItemBatch>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<StockMovement>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Shift>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Sale>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<SaleLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<SalePayment>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<HeldSale>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<AuditLog>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<User>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Role>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Permission>().HasQueryFilter(x => !x.IsDeleted);
        b.Entity<RolePermission>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<UserRole>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<RefreshTokenRecord>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<DenominationSetting>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ShiftFloatLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<DrawerMovement>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ChangeRequest>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<ChangeEvent>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<SaleReturn>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<SaleReturnLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<StockCount>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<StockCountLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Wastage>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Supplier>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<PurchaseOrder>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<PurchaseOrderLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<GoodsReceipt>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<GoodsReceiptLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Customer>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<CustomerLedger>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<LoyaltyTransaction>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Promotion>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<Coupon>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<DeliveryZone>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<OnlineOrder>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<OnlineOrderLine>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<PaymentProof>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<OrderStatusHistory>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<StoreSetting>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);
        b.Entity<WhatsAppMessage>().HasQueryFilter(x => !x.IsDeleted && x.TenantId == _tenant.TenantId);

        b.Entity<Customer>().HasIndex(x => new { x.TenantId, x.Phone }).IsUnique();
        b.Entity<Coupon>().HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        b.Entity<PaymentProof>().HasIndex(x => new { x.TenantId, x.FileHash }).IsUnique();
        b.Entity<OnlineOrder>().HasIndex(x => x.TrackingToken).IsUnique();

        b.Entity<SaleReturn>().HasMany(x => x.Lines).WithOne(x => x.SaleReturn).HasForeignKey(x => x.ReturnId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<StockCount>().HasMany(x => x.Lines).WithOne(x => x.StockCount).HasForeignKey(x => x.StockCountId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<PurchaseOrder>().HasMany(x => x.Lines).WithOne(x => x.PurchaseOrder).HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<GoodsReceipt>().HasMany(x => x.Lines).WithOne(x => x.Receipt).HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OnlineOrder>().HasMany(x => x.Lines).WithOne(x => x.Order).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OnlineOrder>().HasMany(x => x.PaymentProofs).WithOne(x => x.Order).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OnlineOrder>().HasMany(x => x.StatusHistory).WithOne(x => x.Order).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OnlineOrder>().ToTable(t =>
            t.HasCheckConstraint("ck_paid_needs_proof", "\"Status\" <> 2 OR \"PaymentProofPath\" IS NOT NULL"));

        b.Entity<User>()
            .HasIndex(x => new { x.TenantId, x.Phone })
            .IsUnique();

        b.Entity<Permission>()
            .HasIndex(x => x.Key)
            .IsUnique();

        b.Entity<ShiftFloatLine>()
            .HasIndex(x => new { x.ShiftId, x.DenominationPiasters })
            .IsUnique();

        // Unique constraints & required indexes (Section 8)
        b.Entity<ItemBarcode>()
            .HasIndex(x => new { x.TenantId, x.Barcode })
            .IsUnique();

        b.Entity<Sale>()
            .HasIndex(x => new { x.TenantId, x.IdempotencyKey })
            .IsUnique();

        b.Entity<Sale>()
            .HasIndex(x => new { x.TenantId, x.BranchId, x.CreatedAt });

        b.Entity<SaleLine>()
            .HasIndex(x => x.SaleId);

        b.Entity<StockLevel>()
            .HasIndex(x => new { x.BranchId, x.ItemId })
            .IsUnique();

        b.Entity<StockMovement>()
            .HasIndex(x => new { x.BranchId, x.ItemId, x.At });

        b.Entity<ItemBatch>()
            .HasIndex(x => new { x.BranchId, x.ItemId, x.ExpiryDate });

        b.Entity<Item>()
            .HasIndex(x => new { x.TenantId, x.Code })
            .IsUnique();

        b.Entity<Item>()
            .HasIndex(x => new { x.TenantId, x.NameAr });

        // Precision rules
        b.Entity<Item>().Property(x => x.TareWeight).HasPrecision(12, 3);
        b.Entity<Item>().Property(x => x.ReorderLevel).HasPrecision(12, 3);
        b.Entity<ItemBarcode>().Property(x => x.UnitFactor).HasPrecision(12, 3);
        b.Entity<ItemUnit>().Property(x => x.Factor).HasPrecision(12, 3);
        b.Entity<ItemPrice>().Property(x => x.MinQty).HasPrecision(12, 3);
        b.Entity<StockLevel>().Property(x => x.Quantity).HasPrecision(12, 3);
        b.Entity<StockLevel>().Property(x => x.ReservedQuantity).HasPrecision(12, 3);
        b.Entity<ItemBatch>().Property(x => x.Quantity).HasPrecision(12, 3);
        b.Entity<StockMovement>().Property(x => x.QuantityDelta).HasPrecision(12, 3);
        b.Entity<StockMovement>().Property(x => x.QuantityBefore).HasPrecision(12, 3);
        b.Entity<StockMovement>().Property(x => x.QuantityAfter).HasPrecision(12, 3);
        b.Entity<SaleLine>().Property(x => x.Quantity).HasPrecision(12, 3);
        b.Entity<SaleLine>().Property(x => x.UnitFactor).HasPrecision(12, 3);
        b.Entity<SaleLine>().Property(x => x.TaxRatePercent).HasPrecision(5, 2);
        b.Entity<TaxRate>().Property(x => x.Rate).HasPrecision(5, 2);

        // Relationships
        b.Entity<Item>()
            .HasMany(x => x.Barcodes)
            .WithOne(x => x.Item)
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Item>()
            .HasMany(x => x.Units)
            .WithOne(x => x.Item)
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Item>()
            .HasMany(x => x.Prices)
            .WithOne(x => x.Item)
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Sale>()
            .HasMany(x => x.Lines)
            .WithOne(x => x.Sale)
            .HasForeignKey(x => x.SaleId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Sale>()
            .HasMany(x => x.Payments)
            .WithOne(x => x.Sale)
            .HasForeignKey(x => x.SaleId)
            .OnDelete(DeleteBehavior.Cascade);

        _ = tenantId;
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ChangeTracker.Entries<BaseEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.TenantId == Guid.Empty)
                    entry.Entity.TenantId = _tenant.TenantId;
                entry.Entity.CreatedAt = now;
                entry.Entity.UpdatedAt = now;
                if (string.IsNullOrWhiteSpace(entry.Entity.CreatedBy))
                    entry.Entity.CreatedBy = _tenant.UserId;
                entry.Entity.UpdatedBy = _tenant.UserId;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
                entry.Entity.UpdatedBy = _tenant.UserId;
                entry.Entity.RowVersion += 1;
            }
        }
        return base.SaveChangesAsync(cancellationToken);
    }
}
