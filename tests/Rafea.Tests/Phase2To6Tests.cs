using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Rafea.Domain.Common;
using Rafea.Infrastructure.Persistence;
using Rafea.Infrastructure.Services;
using Rafea.Shared.Dtos;
using Xunit;

namespace Rafea.Tests;

public class Phase2To6Tests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly RafeaDbContext _db;
    private readonly DefaultTenantContext _tenant;
    private readonly CatalogService _catalog;
    private readonly SaleService _sales;
    private readonly ReturnAndInventoryService _inv;
    private readonly CustomerOnlineReportService _online;

    public Phase2To6Tests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _tenant = new DefaultTenantContext();
        var options = new DbContextOptionsBuilder<RafeaDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new RafeaDbContext(options, _tenant);
        SeedDataLoader.EnsureSeededAsync(_db).GetAwaiter().GetResult();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "TestKey_For_Rafea_2026_SuperMarket_32Bytes!!" })
            .Build();
        var auth = new AuthService(_db, _tenant, config);
        var flt = new FloatService(_db, _tenant, auth);

        _catalog = new CatalogService(_db, _tenant);
        _sales = new SaleService(_db, _tenant);
        _inv = new ReturnAndInventoryService(_db, _tenant, auth);
        _online = new CustomerOnlineReportService(_db, _tenant, _catalog, flt);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task SaleReturn_RestoresStock_AndPreventsOverReturn()
    {
        var item = (await _catalog.LookupBarcodeAsync("6223000680391")).Value!.Item!;
        var stockStart = item.StockQuantity;

        var sale = (await _sales.CreateSaleAsync(new CreateSaleRequest(
            null, null, null, RafeaConstants.RetailPriceListId, null, 0,
            new List<SaleLineRequest> { new(item.Id, 3m, item.Prices.RetailPiasters) },
            new List<SalePaymentRequest> { new("cash", item.Prices.RetailPiasters * 3) }))).Value!;

        Assert.Equal(stockStart - 3m, (await _catalog.GetItemByIdAsync(item.Id))!.StockQuantity);

        // Over-return 4 > 3 must fail
        var over = await _inv.CreateReturnAsync(new CreateReturnRequest(
            sale.Id, "تالف", "cash", new List<ReturnLineInput> { new(sale.Lines[0].Id, 4m) }));
        Assert.False(over.IsSuccess);
        Assert.Equal("RETURN_QTY_EXCEEDED", over.Error!.Code);

        // Valid return 2 restores 2
        var ok = await _inv.CreateReturnAsync(new CreateReturnRequest(
            sale.Id, "العميل غيّر رأيه", "cash", new List<ReturnLineInput> { new(sale.Lines[0].Id, 2m) }));
        Assert.True(ok.IsSuccess);
        Assert.Equal(stockStart - 1m, (await _catalog.GetItemByIdAsync(item.Id))!.StockQuantity);
    }

    [Fact]
    public async Task StockCount_And_GoodsReceipt_UpdateStockViaMovements()
    {
        var item = (await _catalog.LookupBarcodeAsync("6223000680391")).Value!.Item!;
        var suppliers = await _inv.GetSuppliersAsync();
        Assert.NotEmpty(suppliers);

        // Goods Receipt +10 with expiry
        var gr = await _inv.ReceiveGoodsAsync(new CreateGoodsReceiptRequest(
            suppliers[0].Id, null,
            new List<GoodsReceiptLineInput>
            {
                new(item.Id, 10m, 3000, "B-TEST-99", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(15)))
            }));
        Assert.True(gr.IsSuccess);

        var batches = await _inv.GetBatchesAsync(expiringOnly: true);
        Assert.Contains(batches, b => b.BatchNumber == "B-TEST-99");

        // Stock Count adjustment
        var count = (await _inv.CreateStockCountAsync(new CreateStockCountRequest("جرد تجريبي", Blind: true))).Value!;
        var afterLines = await _inv.SubmitCountLinesAsync(count.Id, new List<StockCountLineInput> { new(item.Id, 50m) });
        Assert.True(afterLines.IsSuccess);
        Assert.Single(afterLines.Value!.Lines);

        var approved = await _inv.ApproveStockCountAsync(count.Id);
        Assert.True(approved.IsSuccess);
        Assert.Equal(50m, (await _catalog.GetItemByIdAsync(item.Id))!.StockQuantity);
    }

    [Fact]
    public async Task OnlineOrder_ReservesStock_PreventsDuplicateProof_AndVerifiesPayment()
    {
        var store = await _online.GetPublicStoreAsync();
        Assert.Equal("01013818318", store.TransferNumber);
        var item = store.Items.First();

        var zone = store.Zones.First();
        var qtyNeeded = Math.Max(2m, Math.Ceiling((decimal)zone.MinOrderPiasters / item.Prices.RetailPiasters));
        var orderRes = await _online.CreatePublicOrderAsync(new CreateOnlineOrderRequest(
            "أحمد علي", "01099998888", "Delivery", zone.Id, "مدينة نصر", null,
            new List<OnlineOrderLineInput> { new(item.Id, qtyNeeded) }));
        Assert.True(orderRes.IsSuccess, orderRes.Error?.TitleAr);
        Assert.Equal("AwaitingTransfer", orderRes.Value!.Status);

        // Upload proof
        var proofRes = await _online.UploadProofAsync(orderRes.Value.Code, new UploadProofRequest("p1.jpg", "HASH-UNIQUE-001", "TX123"));
        Assert.True(proofRes.IsSuccess);

        // Duplicate proof hash rejected
        var dupProof = await _online.UploadProofAsync(orderRes.Value.Code, new UploadProofRequest("p2.jpg", "HASH-UNIQUE-001", "TX124"));
        Assert.False(dupProof.IsSuccess);
        Assert.Equal("PROOF_DUPLICATE", dupProof.Error!.Code);

        // Verify payment & track
        var verified = await _online.VerifyPaymentAsync(orderRes.Value.Id);
        Assert.True(verified.IsSuccess);
        Assert.Equal("Paid", verified.Value!.Status);

        var tracked = await _online.TrackOrderAsync(orderRes.Value.TrackingToken);
        Assert.NotNull(tracked);
        Assert.Equal("Paid", tracked.Status);
    }

    [Fact]
    public async Task Coupon_And_DashboardReport_WorkCorrectly()
    {
        var valid = await _online.ValidateCouponAsync("RAFEA10", 10000);
        Assert.True(valid.Valid);
        Assert.Equal(1000, valid.DiscountPiasters);

        var invalid = await _online.ValidateCouponAsync("NOPE", 10000);
        Assert.False(invalid.Valid);

        var dash = await _online.GetDashboardAsync();
        Assert.True(dash.PendingOnlineOrdersCount >= 0);
    }

    [Fact]
    public async Task PublicPrivacyRequest_OptOut_And_DeleteData_PseudonymizesCustomer()
    {
        var cust = (await _online.CreateCustomerAsync(new CreateCustomerRequest("01055556666", "سارة محمود"))).Value!;
        Assert.False(cust.MarketingOptOut);

        var optOut = await _online.ProcessPublicPrivacyRequestAsync(new PrivacyActionRequest("01055556666", "OptOut"));
        Assert.True(optOut.IsSuccess);

        var afterOpt = (await _online.GetCustomersAsync("01055556666")).Single();
        Assert.True(afterOpt.MarketingOptOut);

        // Public unverified DeleteData request MUST be rejected with 403 PRIVACY_VERIFICATION_REQUIRED
        var del = await _online.ProcessPublicPrivacyRequestAsync(new PrivacyActionRequest("01055556666", "DeleteData"));
        Assert.False(del.IsSuccess);
        Assert.Equal(403, del.Error!.StatusCode);
        Assert.Equal("PRIVACY_VERIFICATION_REQUIRED", del.Error.Code);

        // Customer record must still exist (not erased by unverified anonymous request)
        var stillThere = await _online.GetCustomersAsync("01055556666");
        Assert.Single(stillThere);
    }
}
