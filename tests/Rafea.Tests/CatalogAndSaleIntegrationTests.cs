using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Rafea.Domain.Common;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Infrastructure.Services;
using Rafea.Shared.Barcode;
using Rafea.Shared.Dtos;
using Xunit;

namespace Rafea.Tests;

public class CatalogAndSaleIntegrationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly RafeaDbContext _db;
    private readonly DefaultTenantContext _tenant;
    private readonly CatalogService _catalog;
    private readonly SaleService _sales;
    private readonly ShiftService _shifts;

    public CatalogAndSaleIntegrationTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _tenant = new DefaultTenantContext();
        var options = new DbContextOptionsBuilder<RafeaDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new RafeaDbContext(options, _tenant);
        SeedDataLoader.EnsureSeededAsync(_db).GetAwaiter().GetResult();

        _catalog = new CatalogService(_db, _tenant);
        _sales = new SaleService(_db, _tenant);
        _shifts = new ShiftService(_db, _tenant);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task LookupBarcode_HandlesFactory_Carton_Scale_Invalid_And_Unknown()
    {
        // Valid EAN-13
        var ean = await _catalog.LookupBarcodeAsync("6223000680391");
        Assert.True(ean.Value!.Found);
        Assert.Equal(1m, ean.Value.UnitFactor);

        // ITF-14 Carton (12x)
        var carton = await _catalog.LookupBarcodeAsync("16223000680398");
        Assert.True(carton.Value!.Found);
        Assert.Equal(12m, carton.Value.UnitFactor);
        Assert.Equal(ean.Value.UnitPricePiasters * 12, carton.Value.UnitPricePiasters);

        // Scale barcode weight
        var scale = await _catalog.LookupBarcodeAsync(
            "2200030125003",
            scaleSettings: new ScaleBarcodeSettings(PrefixLength: 1, PluLength: 5, ValueLength: 5, Mode: ScaleMode.Weight));
        // If PLU 20003 exists (fallback has 20003 minced beef; CSV has 20003 potatoes)
        Assert.True(scale.Value!.Found);
        Assert.True(scale.Value.IsScaleBarcode);
        Assert.Equal(1.250m, scale.Value.SuggestedQuantity);

        // Invalid check digit
        var bad = await _catalog.LookupBarcodeAsync("6223000680399");
        Assert.False(bad.Value!.Found);
        Assert.Equal("BARCODE_CHECK_DIGIT_INVALID", bad.Value.ErrorCode);

        // Unknown valid barcode
        var unknown = await _catalog.LookupBarcodeAsync("9999999999994");
        Assert.False(unknown.Value!.Found);
        Assert.Equal("ITEM_NOT_FOUND", unknown.Value.ErrorCode);
    }

    [Fact]
    public async Task CreateItem_DuplicateBarcode_Returns409Conflict()
    {
        var req = new CreateItemRequest(
            "صنف مكرر", null, null, null, "قطعة", false, false, null,
            5, 1000, 14m, 2000, null, null, "6223000680391", "Factory", null, 10, false);

        var res = await _catalog.CreateItemAsync(req);
        Assert.False(res.IsSuccess);
        Assert.Equal(409, res.Error!.StatusCode);
        Assert.Equal("ITEM_BARCODE_DUPLICATE", res.Error.Code);
    }

    [Fact]
    public async Task CreateSale_DeductsStockViaMovement_IsIdempotent_AndUpdatesShiftCash()
    {
        var item = (await _catalog.LookupBarcodeAsync("6223000680391")).Value!.Item!;
        var stockBefore = item.StockQuantity;
        var shiftBefore = (await _shifts.GetCurrentShiftAsync())!;

        var idempKey = Guid.NewGuid();
        var saleReq = new CreateSaleRequest(
            BranchId: RafeaConstants.MainBranchId,
            ShiftId: shiftBefore.Id,
            DeviceId: RafeaConstants.DefaultDeviceId,
            PriceListId: RafeaConstants.RetailPriceListId,
            CustomerPhone: null,
            InvoiceDiscountPiasters: 0,
            Lines: new List<SaleLineRequest>
            {
                new(item.Id, 2m, item.Prices.RetailPiasters, 0, 1m, item.BaseUnit, "6223000680391", false)
            },
            Payments: new List<SalePaymentRequest>
            {
                new("cash", 10000) // 100.00 EGP paid
            },
            IdempotencyKey: idempKey);

        var first = await _sales.CreateSaleAsync(saleReq);
        Assert.True(first.IsSuccess);
        Assert.False(first.Value!.WasDuplicate);
        Assert.Equal(item.Prices.RetailPiasters * 2, first.Value.TotalPiasters);
        Assert.Equal(10000 - first.Value.TotalPiasters, first.Value.ChangeDuePiasters);
        Assert.True(first.Value.TaxTotalPiasters > 0);

        // Retry with SAME idempotencyKey => must NOT double-deduct stock or cash
        var dup = await _sales.CreateSaleAsync(saleReq);
        Assert.True(dup.IsSuccess);
        Assert.True(dup.Value!.WasDuplicate);
        Assert.Equal(first.Value.Id, dup.Value.Id);

        var stockAfter = (await _catalog.GetItemByIdAsync(item.Id))!.StockQuantity;
        Assert.Equal(stockBefore - 2m, stockAfter);

        var movement = await _db.StockMovements
            .Where(m => m.ItemId == item.Id && m.Type == StockMovementType.Sale)
            .ToListAsync();
        Assert.Single(movement);
        Assert.Equal(-2m, movement[0].QuantityDelta);

        var shiftAfter = (await _shifts.GetCurrentShiftAsync())!;
        Assert.Equal(shiftBefore.ExpectedCashPiasters + first.Value.TotalPiasters, shiftAfter.ExpectedCashPiasters);

        // Voiding sale restores stock via SaleReturn movement
        var voidRes = await _sales.VoidSaleAsync(first.Value.Id, "اختبار إلغاء");
        Assert.True(voidRes.IsSuccess);
        Assert.Equal("Voided", voidRes.Value!.Status);
        Assert.Equal(stockBefore, (await _catalog.GetItemByIdAsync(item.Id))!.StockQuantity);
    }

    [Fact]
    public async Task CreateSale_CartonBarcode_DeductsFactor12FromStock()
    {
        var carton = (await _catalog.LookupBarcodeAsync("16223000680398")).Value!;
        var stockBefore = carton.Item!.StockQuantity;

        var res = await _sales.CreateSaleAsync(new CreateSaleRequest(
            BranchId: null, ShiftId: null, DeviceId: null,
            PriceListId: RafeaConstants.RetailPriceListId,
            CustomerPhone: null, InvoiceDiscountPiasters: 0,
            Lines: new List<SaleLineRequest>
            {
                new(carton.Item.Id, 1m, carton.UnitPricePiasters, 0, carton.UnitFactor, carton.UnitName, "16223000680398", false)
            },
            Payments: new List<SalePaymentRequest> { new("card", carton.UnitPricePiasters) }));

        Assert.True(res.IsSuccess);
        var stockAfter = (await _catalog.GetItemByIdAsync(carton.Item.Id))!.StockQuantity;
        Assert.Equal(stockBefore - 12m, stockAfter);
    }

    [Fact]
    public async Task Api_Health_And_Items_And_PriceLists_WorkEndToEnd()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        // Unauthenticated requests to protected endpoints MUST return 401
        var unauth = await client.GetAsync("/api/v1/price-lists");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // Authenticate as Owner
        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("01000000001", "1234", null, "test-device"));
        loginResp.EnsureSuccessStatusCode();
        var session = await loginResp.Content.ReadFromJsonAsync<LoginResponseDto>();
        Assert.NotNull(session);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session!.AccessToken);

        var priceLists = await client.GetFromJsonAsync<List<PriceListDto>>("/api/v1/price-lists");
        Assert.NotNull(priceLists);
        Assert.Equal(3, priceLists.Count);

        var items = await client.GetFromJsonAsync<PagedResult<ItemDto>>("/api/v1/items?pageSize=20");
        Assert.NotNull(items);
        Assert.True(items.Total >= 5);

        // Cashier must receive 403 on Owner/Manager endpoints
        var cashierResp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("01013818318", "1234", null, "test-cashier"));
        cashierResp.EnsureSuccessStatusCode();
        var cashierSession = await cashierResp.Content.ReadFromJsonAsync<LoginResponseDto>();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cashierSession!.AccessToken);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/reports/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/orders")).StatusCode);
    }
}
