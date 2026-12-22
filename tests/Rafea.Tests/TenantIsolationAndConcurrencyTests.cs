using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Rafea.Application.Common;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Infrastructure.Services;
using Rafea.Shared.Dtos;
using Xunit;

namespace Rafea.Tests;

public class TenantIsolationAndConcurrencyTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly DbContextOptions<RafeaDbContext> _options;

    public TenantIsolationAndConcurrencyTests()
    {
        _conn = new SqliteConnection("Data Source=:memory:");
        _conn.Open();
        _options = new DbContextOptionsBuilder<RafeaDbContext>()
            .UseSqlite(_conn)
            .Options;

        var seedCtx = new FixedTenantContext(TenantA, BranchA, DeviceA, "owner-a");
        using var db = new RafeaDbContext(_options, seedCtx);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _conn.Dispose();

    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid BranchA = Guid.Parse("aaaa0001-0000-0000-0000-000000000001");
    private static readonly Guid DeviceA = Guid.Parse("aaaa0002-0000-0000-0000-000000000001");
    private static readonly Guid TaxA = Guid.Parse("aaaa0003-0000-0000-0000-000000000001");

    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid BranchB = Guid.Parse("bbbb0001-0000-0000-0000-000000000001");
    private static readonly Guid DeviceB = Guid.Parse("bbbb0002-0000-0000-0000-000000000001");
    private static readonly Guid TaxB = Guid.Parse("bbbb0003-0000-0000-0000-000000000001");

    [Fact]
    public async Task TwoTenants_AreStrictlyIsolated_OnItemsAndCustomersAndStock()
    {
        var ctxA = new FixedTenantContext(TenantA, BranchA, DeviceA, "owner-a");
        var ctxB = new FixedTenantContext(TenantB, BranchB, DeviceB, "owner-b");

        await using (var dbA = new RafeaDbContext(_options, ctxA))
        {
            dbA.Tenants.Add(new Tenant { Id = TenantA, TenantId = TenantA, Name = "محل أ", Slug = "store-a" });
            dbA.Branches.Add(new Branch { Id = BranchA, TenantId = TenantA, Name = "فرع أ" });
            dbA.TaxRates.Add(new TaxRate { Id = TaxA, TenantId = TenantA, Name = "VAT 14%", Rate = 14m, IsIncludedInPrice = true });
            dbA.Items.Add(new Item { TenantId = TenantA, NameAr = "صنف سري أ", Code = "A-001", BaseUnit = "قطعة", TaxRateId = TaxA });
            dbA.Customers.Add(new Customer { TenantId = TenantA, Name = "عميل أ", Phone = "01011111111" });
            await dbA.SaveChangesAsync();
        }

        await using (var dbB = new RafeaDbContext(_options, ctxB))
        {
            dbB.Tenants.Add(new Tenant { Id = TenantB, TenantId = TenantB, Name = "محل ب", Slug = "store-b" });
            dbB.Branches.Add(new Branch { Id = BranchB, TenantId = TenantB, Name = "فرع ب" });
            dbB.TaxRates.Add(new TaxRate { Id = TaxB, TenantId = TenantB, Name = "VAT 14%", Rate = 14m, IsIncludedInPrice = true });
            dbB.Items.Add(new Item { TenantId = TenantB, NameAr = "صنف سري ب", Code = "B-001", BaseUnit = "قطعة", TaxRateId = TaxB });
            dbB.Customers.Add(new Customer { TenantId = TenantB, Name = "عميل ب", Phone = "01022222222" });
            await dbB.SaveChangesAsync();
        }

        // Tenant A MUST only see Tenant A's items and customers
        await using (var dbA = new RafeaDbContext(_options, ctxA))
        {
            var itemsA = await dbA.Items.ToListAsync();
            var custsA = await dbA.Customers.ToListAsync();
            Assert.Single(itemsA);
            Assert.Equal("صنف سري أ", itemsA[0].NameAr);
            Assert.Single(custsA);
            Assert.Equal("عميل أ", custsA[0].Name);
        }

        // Tenant B MUST only see Tenant B's items and customers
        await using (var dbB = new RafeaDbContext(_options, ctxB))
        {
            var itemsB = await dbB.Items.ToListAsync();
            var custsB = await dbB.Customers.ToListAsync();
            Assert.Single(itemsB);
            Assert.Equal("صنف سري ب", itemsB[0].NameAr);
            Assert.Single(custsB);
            Assert.Equal("عميل ب", custsB[0].Name);
        }
    }

    [Fact]
    public async Task RecordWastage_RejectsQuantityExceedingStock()
    {
        var ctx = new FixedTenantContext(TenantA, BranchA, DeviceA, "owner-a");
        await using var db = new RafeaDbContext(_options, ctx);

        db.TaxRates.Add(new TaxRate { Id = TaxA, TenantId = TenantA, Name = "VAT 14%", Rate = 14m, IsIncludedInPrice = true });
        var item = new Item { TenantId = TenantA, NameAr = "لبن", Code = "MILK-1", BaseUnit = "علبة", LastCostPiasters = 2000, TaxRateId = TaxA };
        db.Items.Add(item);
        db.StockLevels.Add(new StockLevel { TenantId = TenantA, BranchId = BranchA, ItemId = item.Id, Quantity = 3m, AvgCostPiasters = 2000 });
        await db.SaveChangesAsync();

        var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "unit-test-only-signing-key-32-bytes-minimum!" })
            .Build();
        var auth = new AuthService(db, ctx, cfg);
        var inv = new ReturnAndInventoryService(db, ctx, auth);

        var res = await inv.RecordWastageAsync(new CreateWastageRequest(item.Id, 5m, "انتهاء صلاحية", null));
        Assert.False(res.IsSuccess);
        Assert.Equal(409, res.Error!.StatusCode);
        Assert.Equal("WASTAGE_EXCEEDS_STOCK", res.Error.Code);

        var stockAfter = await db.StockLevels.FirstAsync(s => s.ItemId == item.Id);
        Assert.Equal(3m, stockAfter.Quantity);
    }

    [Fact]
    public async Task OpenShift_PreventsDoubleOpenOnSameDevice()
    {
        var ctx = new FixedTenantContext(TenantA, BranchA, DeviceA, "cashier-a");
        await using var db = new RafeaDbContext(_options, ctx);
        var shifts = new ShiftService(db, ctx);

        var first = await shifts.OpenShiftAsync(new OpenShiftRequest(100000, "وردية 1"));
        Assert.True(first.IsSuccess);

        var second = await shifts.OpenShiftAsync(new OpenShiftRequest(50000, "وردية 2"));
        Assert.False(second.IsSuccess);
        Assert.Equal(409, second.Error!.StatusCode);
        Assert.Equal("SHIFT_ALREADY_OPEN", second.Error.Code);
    }

    [Fact]
    public async Task CustomerTotalSpend_CountsCompletedSalesAndExcludesVoided()
    {
        var ctx = new FixedTenantContext(TenantA, BranchA, DeviceA, "owner-a");
        await using var db = new RafeaDbContext(_options, ctx);

        db.Customers.Add(new Customer { TenantId = TenantA, Name = "محمود", Phone = "01077778888" });
        db.Sales.AddRange(
            new Sale { TenantId = TenantA, BranchId = BranchA, DeviceId = DeviceA, IdempotencyKey = Guid.NewGuid(), InvoiceNumber = "R-01", Status = SaleStatus.Completed, CustomerPhone = "01077778888", TotalPiasters = 15000 },
            new Sale { TenantId = TenantA, BranchId = BranchA, DeviceId = DeviceA, IdempotencyKey = Guid.NewGuid(), InvoiceNumber = "R-02", Status = SaleStatus.Completed, CustomerPhone = "01077778888", TotalPiasters = 5000 },
            new Sale { TenantId = TenantA, BranchId = BranchA, DeviceId = DeviceA, IdempotencyKey = Guid.NewGuid(), InvoiceNumber = "R-03", Status = SaleStatus.Voided, CustomerPhone = "01077778888", TotalPiasters = 99000 });
        await db.SaveChangesAsync();

        var cat = new CatalogService(db, ctx);
        var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "unit-test-only-signing-key-32-bytes-minimum!" })
            .Build();
        var flt = new FloatService(db, ctx, new AuthService(db, ctx, cfg));
        var svc = new CustomerOnlineReportService(db, ctx, cat, flt);

        var list = await svc.GetCustomersAsync("01077778888");
        var cust = Assert.Single(list);
        Assert.Equal(20000, cust.TotalSpentPiasters);
        Assert.Equal(2, cust.SalesCount);
    }

    [Fact]
    public async Task CreateReturn_RejectsExceedingRemainingQtyAfterPartialReturn()
    {
        var ctx = new FixedTenantContext(TenantA, BranchA, DeviceA, "cashier-a");
        await using var db = new RafeaDbContext(_options, ctx);

        db.TaxRates.Add(new TaxRate { Id = TaxA, TenantId = TenantA, Name = "VAT 14%", Rate = 14m, IsIncludedInPrice = true });
        var item = new Item { TenantId = TenantA, NameAr = "شاي", Code = "TEA-1", BaseUnit = "علبة", LastCostPiasters = 1000, TaxRateId = TaxA };
        db.Items.Add(item);
        db.StockLevels.Add(new StockLevel { TenantId = TenantA, BranchId = BranchA, ItemId = item.Id, Quantity = 10m, AvgCostPiasters = 1000 });

        var shift = new Shift { TenantId = TenantA, BranchId = BranchA, DeviceId = DeviceA, ShiftNumber = 1, OpeningCashPiasters = 50000, ExpectedCashPiasters = 50000, Status = ShiftStatus.Open };
        db.Shifts.Add(shift);

        var saleLine = new SaleLine { TenantId = TenantA, ItemId = item.Id, ItemNameAr = "شاي", UnitName = "علبة", UnitFactor = 1m, Quantity = 3m, UnitPricePiasters = 2000, LineTotalPiasters = 6000 };
        var sale = new Sale { TenantId = TenantA, BranchId = BranchA, DeviceId = DeviceA, ShiftId = shift.Id, IdempotencyKey = Guid.NewGuid(), InvoiceNumber = "R-RET-1", Status = SaleStatus.Completed, TotalPiasters = 6000, Lines = new List<SaleLine> { saleLine } };
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "unit-test-only-signing-key-32-bytes-minimum!" })
            .Build();
        var retSvc = new ReturnAndInventoryService(db, ctx, new AuthService(db, ctx, cfg));

        // First partial return: 2 of 3 units => succeeds
        var first = await retSvc.CreateReturnAsync(new CreateReturnRequest(sale.Id, "عميل غيّر رأيه", "Cash", new List<ReturnLineInput> { new(saleLine.Id, 2m) }));
        Assert.True(first.IsSuccess);

        // Second return attempting 2 units (only 1 remaining!) => MUST be rejected
        var second = await retSvc.CreateReturnAsync(new CreateReturnRequest(sale.Id, "محاولة زيادة", "Cash", new List<ReturnLineInput> { new(saleLine.Id, 2m) }));
        Assert.False(second.IsSuccess);
        Assert.Equal("RETURN_QTY_EXCEEDED", second.Error!.Code);

        // Returning the remaining 1 unit => succeeds
        var third = await retSvc.CreateReturnAsync(new CreateReturnRequest(sale.Id, "باقي الكمية", "Cash", new List<ReturnLineInput> { new(saleLine.Id, 1m) }));
        Assert.True(third.IsSuccess);
    }

    private sealed class FixedTenantContext(Guid tenantId, Guid branchId, Guid deviceId, string userId) : ITenantContext
    {
        public Guid TenantId { get; } = tenantId;
        public Guid BranchId { get; } = branchId;
        public Guid DeviceId { get; } = deviceId;
        public string UserId { get; } = userId;
    }
}
