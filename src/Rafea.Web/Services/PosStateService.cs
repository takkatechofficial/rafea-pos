using System.Text.Json;
using Microsoft.JSInterop;
using Rafea.Shared.Dtos;
using Rafea.Shared.Money;
using Rafea.Shared.Text;

namespace Rafea.Web.Services;

public sealed class CartLine
{
    public Guid LineKey { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    public string ItemNameAr { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string UnitName { get; set; } = "حبة";
    public decimal UnitFactor { get; set; } = 1m;
    public string? Barcode { get; set; }
    public bool IsWeighed { get; set; }
    public decimal TaxRatePercent { get; set; } = 14m;
    public decimal Quantity { get; set; } = 1m;
    public long UnitPricePiasters { get; set; }
    public long DiscountPiasters { get; set; }
    public long RetailBasePiasters { get; set; }
    public long HalfBasePiasters { get; set; }
    public bool HalfIsAutoDerived { get; set; }
    public long WholesaleBasePiasters { get; set; }
    public string? WarningAr { get; set; }

    public long GrossPiasters => (long)Math.Round(Quantity * UnitPricePiasters, MidpointRounding.AwayFromZero);
    public long LineTotalPiasters => Math.Max(0, GrossPiasters - DiscountPiasters);
    public long TaxPiasters => MoneyHelper.ExtractVatInclusive(LineTotalPiasters, TaxRatePercent);
}

public sealed class PosStateService
{
    private readonly RafeaApiClient _api;
    private readonly IJSRuntime _js;
    private IJSObjectReference? _storageMod;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public event Action? Changed;

    public List<PriceListDto> PriceLists { get; private set; } = new();
    public PriceListDto? ActivePriceList { get; private set; }
    public List<ItemDto> CachedCatalog { get; private set; } = new();
    public ShiftSummaryDto? CurrentShift { get; private set; }
    public List<CartLine> Cart { get; private set; } = new();
    public long InvoiceDiscountPiasters { get; set; }
    public int HeldCount { get; private set; }
    public bool IsOffline { get; private set; }
    public int PendingOutboxCount { get; private set; }
    public List<string> RecentPhones { get; private set; } = new();
    public LoginResponseDto? CurrentSession { get; private set; }
    public ShiftFloatStatusDto? FloatStatus { get; private set; }
    public string Theme { get; private set; } = "light";
    public PublicBrandingDto? Branding { get; private set; }

    public string? ToastMessage { get; private set; }
    public string ToastKind { get; private set; } = "default";
    private CancellationTokenSource? _toastCts;

    public long SubTotalPiasters => Cart.Sum(c => c.GrossPiasters);
    public long LineDiscountsPiasters => Cart.Sum(c => c.DiscountPiasters);
    public long TotalDiscountPiasters => LineDiscountsPiasters + InvoiceDiscountPiasters;
    public long TotalPiasters => Math.Max(0, SubTotalPiasters - TotalDiscountPiasters);
    public long TaxTotalPiasters => Cart.Sum(c => c.TaxPiasters);
    public decimal TotalQuantity => Cart.Sum(c => c.Quantity);

    public long RetailSavingsPiasters
    {
        get
        {
            long retailSum = Cart.Sum(c => (long)Math.Round(c.Quantity * c.RetailBasePiasters * c.UnitFactor, MidpointRounding.AwayFromZero));
            return Math.Max(0, retailSum - TotalPiasters);
        }
    }

    public PosStateService(RafeaApiClient api, IJSRuntime js)
    {
        _api = api;
        _js = js;
    }

    private async Task<IJSObjectReference?> GetStorageAsync()
    {
        if (_storageMod is not null) return _storageMod;
        try { _storageMod = await _js.InvokeAsync<IJSObjectReference>("import", "./js/storage.js"); }
        catch { }
        return _storageMod;
    }

    public async Task InitializeAsync()
    {
        var storage = await GetStorageAsync();
        if (storage is not null)
        {
            try { Theme = await storage.InvokeAsync<string>("getTheme") ?? "light"; } catch { }
            var sessionJson = await storage.InvokeAsync<string?>("loadKv", "auth_session");
            if (!string.IsNullOrWhiteSpace(sessionJson))
            {
                try
                {
                    CurrentSession = JsonSerializer.Deserialize<LoginResponseDto>(sessionJson, JsonOpts);
                    _api.SetAccessToken(CurrentSession?.AccessToken);
                }
                catch { }
            }
            var phonesJson = await storage.InvokeAsync<string?>("loadKv", "recent_phones");
            if (!string.IsNullOrWhiteSpace(phonesJson))
            {
                try { RecentPhones = JsonSerializer.Deserialize<List<string>>(phonesJson, JsonOpts) ?? new(); } catch { }
            }
            var outbox = await storage.InvokeAsync<JsonElement[]>("getOutboxAll");
            PendingOutboxCount = outbox?.Length ?? 0;
        }

        await RefreshBrandingAsync();

        // Load catalog sync (fallback to IndexedDB cache when offline)
        var syncRes = await _api.SyncCatalogAsync();
        if (syncRes.Ok && syncRes.Data is not null)
        {
            IsOffline = false;
            PriceLists = syncRes.Data.PriceLists;
            CachedCatalog = syncRes.Data.Items;
            ActivePriceList ??= PriceLists.FirstOrDefault(p => p.IsDefault) ?? PriceLists.FirstOrDefault();

            if (storage is not null)
            {
                await storage.InvokeVoidAsync("saveKv", "catalog_cache", JsonSerializer.Serialize(syncRes.Data, JsonOpts));
            }
        }
        else if (syncRes.IsNetworkError)
        {
            IsOffline = true;
            if (storage is not null)
            {
                var cached = await storage.InvokeAsync<string?>("loadKv", "catalog_cache");
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    var dto = JsonSerializer.Deserialize<CatalogSyncDto>(cached, JsonOpts);
                    if (dto is not null)
                    {
                        PriceLists = dto.PriceLists;
                        CachedCatalog = dto.Items;
                        ActivePriceList ??= PriceLists.FirstOrDefault(p => p.IsDefault) ?? PriceLists.FirstOrDefault();
                    }
                }
            }
        }

        await RefreshShiftAsync();
        await RefreshHeldCountAsync();
        Notify();
    }

    public async Task RefreshBrandingAsync()
    {
        try
        {
            var res = await _api.GetPublicBrandingAsync();
            if (res.Ok && res.Data is not null)
            {
                Branding = res.Data;
                await ApplyBrandingAsync();
            }
        }
        catch { }
    }

    public async Task ApplyBrandingAsync()
    {
        if (Branding is null) return;
        try
        {
            await _js.InvokeVoidAsync("eval", $"document.documentElement.style.setProperty('--rf-accent','{EscapeCss(Branding.PrimaryColor)}'); document.documentElement.style.setProperty('--rf-accent-ink','{EscapeCss(Branding.PrimaryColor)}'); document.documentElement.style.setProperty('--rf-success','{EscapeCss("#4ECDC4")}');");
        }
        catch { }
    }

    private static string EscapeCss(string? v)
    {
        var s = (v ?? "").Trim();
        if (s.Length > 20) s = s[..20];
        return new string(s.Where(c => char.IsLetterOrDigit(c) || c is '#' or '(' or ')' or ',' or '.' or '%' or ' ').ToArray());
    }

    public async Task RefreshShiftAsync()
    {
        var res = await _api.GetCurrentShiftAsync();
        if (res.Ok)
        {
            CurrentShift = res.Data;
            if (CurrentShift is not null)
                await RefreshFloatAsync();
            else
                FloatStatus = null;
        }
        Notify();
    }

    public async Task RefreshFloatAsync()
    {
        if (CurrentShift is null) { FloatStatus = null; return; }
        var res = await _api.GetShiftFloatAsync(CurrentShift.Id);
        if (res.Ok) FloatStatus = res.Data;
        Notify();
    }

    public bool HasPermission(string key) =>
        CurrentSession?.User.Permissions.Contains(key, StringComparer.OrdinalIgnoreCase) == true;

    public int MaxDiscountPercent => CurrentSession?.User.MaxDiscountPercent ?? 10;

    public async Task SetSessionAsync(LoginResponseDto? session)
    {
        CurrentSession = session;
        _api.SetAccessToken(session?.AccessToken);
        var storage = await GetStorageAsync();
        if (storage is not null)
        {
            await storage.InvokeVoidAsync("saveKv", "auth_session",
                session is null ? "" : JsonSerializer.Serialize(session, JsonOpts));
        }
        Notify();
    }

    public async Task ToggleThemeAsync()
    {
        var next = Theme == "dark" ? "light" : "dark";
        var storage = await GetStorageAsync();
        if (storage is not null)
        {
            try { Theme = await storage.InvokeAsync<string>("setTheme", next); } catch { Theme = next; }
        }
        else
        {
            Theme = next;
        }
        Notify();
    }

    public async Task LogoutAsync()
    {
        if (CurrentSession is not null)
            await _api.LogoutAsync(CurrentSession.DeviceId);
        await SetSessionAsync(null);
    }

    public async Task RefreshHeldCountAsync()
    {
        var res = await _api.GetHeldSalesAsync();
        if (res.Ok && res.Data is not null) HeldCount = res.Data.Count;
        Notify();
    }

    public CartLine AddItem(ItemDto item, decimal qty = 1m, decimal? unitFactor = null, string? unitName = null, string? barcode = null, long? overrideUnitPrice = null, string? warningAr = null)
    {
        var factor = unitFactor ?? 1m;
        var resolvedBarcode = barcode ?? item.Barcodes.FirstOrDefault()?.Barcode;
        var existing = Cart.FirstOrDefault(c => c.ItemId == item.Id && c.Barcode == resolvedBarcode && c.UnitFactor == factor);
        if (existing is not null)
        {
            existing.Quantity += qty;
            if (!string.IsNullOrWhiteSpace(warningAr)) existing.WarningAr = warningAr;
            Notify();
            return existing;
        }

        var unit = item.Units.FirstOrDefault(u => u.IsDefaultSale) ?? item.Units.FirstOrDefault();
        var retail = item.Prices.RetailPiasters;
        var baseHalf = item.Prices.HalfWholesalePiasters > 0 ? item.Prices.HalfWholesalePiasters : retail;
        var baseWholesale = item.Prices.WholesalePiasters > 0 ? item.Prices.WholesalePiasters : retail;
        var chosen = GetPriceForList(ActivePriceList?.Kind, retail, baseHalf, baseWholesale);
        var unitPrice = overrideUnitPrice ?? (long)Math.Round(chosen * factor, MidpointRounding.AwayFromZero);

        var line = new CartLine
        {
            ItemId = item.Id,
            ItemNameAr = item.NameAr,
            ImageUrl = item.ImageUrl,
            UnitName = unitName ?? unit?.UnitName ?? item.BaseUnit ?? "حبة",
            UnitFactor = factor,
            Barcode = resolvedBarcode,
            IsWeighed = item.IsWeighed,
            TaxRatePercent = item.TaxRatePercent,
            Quantity = qty,
            UnitPricePiasters = unitPrice,
            RetailBasePiasters = retail,
            HalfBasePiasters = baseHalf,
            HalfIsAutoDerived = item.Prices.HalfWholesaleIsAutoDerived,
            WholesaleBasePiasters = baseWholesale,
            WarningAr = warningAr
        };
        Cart.Add(line);
        Notify();
        return line;
    }

    public List<ItemDto> SearchLocalCatalog(string q, int take = 20)
    {
        if (string.IsNullOrWhiteSpace(q)) return new();
        var n = q.Trim();
        return CachedCatalog
            .Where(i => i.IsActive && ((i.NameAr?.Contains(n, StringComparison.OrdinalIgnoreCase) ?? false)
                || (i.NameEn?.Contains(n, StringComparison.OrdinalIgnoreCase) ?? false)
                || (i.Barcodes.Any(b => b.Barcode.Contains(n, StringComparison.OrdinalIgnoreCase)))
                || (i.Code?.Contains(n, StringComparison.OrdinalIgnoreCase) ?? false)))
            .Take(take)
            .ToList();
    }

    public async Task EnqueueOfflineSaleAsync(CreateSaleRequest req)
    {
        await EnqueueOutboxAsync(req);
    }

    public void UpdateQuantity(Guid lineKey, decimal newQty)
    {
        var line = Cart.FirstOrDefault(c => c.LineKey == lineKey);
        if (line is null) return;
        if (newQty <= 0) Cart.Remove(line);
        else line.Quantity = newQty;
        Notify();
    }

    public void RemoveLine(Guid lineKey)
    {
        Cart.RemoveAll(c => c.LineKey == lineKey);
        Notify();
    }

    public void ClearCart()
    {
        Cart.Clear();
        InvoiceDiscountPiasters = 0;
        Notify();
    }

    public void SetPriceList(PriceListDto? list)
    {
        ActivePriceList = list;
        foreach (var line in Cart)
        {
            var newBase = GetPriceForList(list?.Kind, line.RetailBasePiasters, line.HalfBasePiasters, line.WholesaleBasePiasters);
            line.UnitPricePiasters = (long)Math.Round(newBase * line.UnitFactor, MidpointRounding.AwayFromZero);
        }
        Notify();
    }

    private static long GetPriceForList(string? kind, long retail, long half, long wholesale) => (kind ?? "").ToLowerInvariant() switch
    {
        "halfwholesale" => half,
        "wholesale" => wholesale,
        _ => retail
    };

    public async Task<ApiCallResult<SaleResponseDto>> CompleteSaleAsync(string method, long receivedPiasters, string? customerPhone)
    {
        if (Cart.Count == 0) return new(false, null, new ApiProblem("local", "السلة فاضية", 400, "EMPTY_CART"));
        if (CurrentShift is null) return new(false, null, new ApiProblem("local", "مفيش وردية مفتوحة", 400, "NO_SHIFT"));

        var payments = new List<SalePaymentRequest> { new(method, receivedPiasters, null) };
        var req = new CreateSaleRequest(
            CurrentSession?.BranchId,
            CurrentShift.Id,
            CurrentSession?.DeviceId,
            ActivePriceList?.Id ?? Guid.Empty,
            customerPhone,
            InvoiceDiscountPiasters,
            Cart.Select(c => new SaleLineRequest(
                c.ItemId,
                c.Quantity,
                c.UnitPricePiasters,
                c.DiscountPiasters,
                c.UnitFactor,
                c.UnitName,
                c.Barcode,
                c.IsWeighed
            )).ToList(),
            payments,
            DateTimeOffset.UtcNow,
            Guid.NewGuid()
        );

        var result = await _api.CreateSaleAsync(req);
        if (result.Ok && result.Data is not null)
        {
            if (!string.IsNullOrWhiteSpace(customerPhone))
                await RememberPhoneAsync(customerPhone);
            ClearCart();
            await RefreshShiftAsync();
            await RefreshHeldCountAsync();
        }
        else if (result.IsNetworkError)
        {
            await EnqueueOutboxAsync(req);
            ClearCart();
            ShowToast("تم حفظ الفاتورة محليًا وهتتزامن لما النت يرجع.", "warning");
        }
        return result;
    }

    private async Task EnqueueOutboxAsync(CreateSaleRequest req)
    {
        var storage = await GetStorageAsync();
        if (storage is null) return;
        var key = req.IdempotencyKey ?? Guid.NewGuid();
        var normalizedReq = req.IdempotencyKey.HasValue ? req : req with { IdempotencyKey = key };
        var json = JsonSerializer.Serialize(normalizedReq, JsonOpts);
        await storage.InvokeVoidAsync("enqueueOutbox", key.ToString(), json);
        PendingOutboxCount++;
        Notify();
    }

    public async Task TrySyncOutboxAsync()
    {
        if (IsOffline) return;
        var storage = await GetStorageAsync();
        if (storage is null) return;
        var items = await storage.InvokeAsync<JsonElement[]>("getOutboxAll");
        if (items is null || items.Length == 0) { PendingOutboxCount = 0; Notify(); return; }

        int synced = 0;
        foreach (var item in items)
        {
            try
            {
                var id = item.TryGetProperty("idempotencyKey", out var kp) ? kp.GetString() : item.TryGetProperty("id", out var ip) ? ip.GetString() : null;
                var payloadJson = item.GetProperty("payloadJson").GetString();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(payloadJson)) continue;
                var req = JsonSerializer.Deserialize<CreateSaleRequest>(payloadJson, JsonOpts);
                if (req is null) continue;
                var res = await _api.CreateSaleAsync(req);
                if (res.Ok)
                {
                    await storage.InvokeVoidAsync("removeOutbox", id);
                    synced++;
                }
                else if (res.IsNetworkError) break;
                else await storage.InvokeVoidAsync("removeOutbox", id);
            }
            catch { break; }
        }
        var remaining = await storage.InvokeAsync<JsonElement[]>("getOutboxAll");
        PendingOutboxCount = remaining?.Length ?? 0;
        if (synced > 0) ShowToast($"تمت مزامنة {synced} فاتورة", "success");
        Notify();
    }

    public async Task RememberPhoneAsync(string phone)
    {
        var normalized = (phone ?? "").Trim().Replace(" ", "");
        if (string.IsNullOrWhiteSpace(normalized)) return;
        RecentPhones.RemoveAll(p => p == normalized);
        RecentPhones.Insert(0, normalized);
        if (RecentPhones.Count > 8) RecentPhones = RecentPhones.Take(8).ToList();
        var storage = await GetStorageAsync();
        if (storage is not null)
            await storage.InvokeVoidAsync("saveKv", "recent_phones", JsonSerializer.Serialize(RecentPhones, JsonOpts));
        Notify();
    }

    public void ShowToast(string message, string kind = "default")
    {
        ToastMessage = message;
        ToastKind = kind;
        Notify();
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2200, token);
                if (!token.IsCancellationRequested)
                {
                    ToastMessage = null;
                    Notify();
                }
            }
            catch { }
        });
    }

    public void Notify() => Changed?.Invoke();
}
