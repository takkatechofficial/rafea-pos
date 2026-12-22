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
    public bool IsCatalogRefreshing { get; private set; }
    public string? CatalogLoadMessage { get; private set; }
    public int PendingOutboxCount { get; private set; }
    public int RejectedOutboxCount { get; private set; }
    public List<OutboxEntryView> OutboxEntries { get; private set; } = new();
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
            try
            {
                var savedPrimary = await storage.InvokeAsync<string>("getBrandPrimary");
                if (!string.IsNullOrWhiteSpace(savedPrimary))
                    await storage.InvokeVoidAsync("setBrandPrimary", savedPrimary);
            }
            catch { }
            try { await storage.InvokeVoidAsync("registerConnectivityListeners", DotNetObjectReference.Create(this)); } catch { }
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
            try
            {
                var themeUserKey = CurrentSession?.User.Id.ToString() ?? "guest";
                Theme = await storage.InvokeAsync<string>("getUserTheme", themeUserKey) ?? "light";
            }
            catch { }
            var phonesJson = await storage.InvokeAsync<string?>("loadKv", "recent_phones");
            if (!string.IsNullOrWhiteSpace(phonesJson))
            {
                try { RecentPhones = JsonSerializer.Deserialize<List<string>>(phonesJson, JsonOpts) ?? new(); } catch { }
            }
            await ReloadOutboxAsync();
            if (!_autoSync) { _autoSync = true; _ = AutoSyncAsync(); }
        }

        await RefreshBrandingAsync();

        // Load the last good catalog BEFORE the network request. This keeps the
        // cashier usable when the API returns 401/403/5xx as well as when offline.
        await LoadCatalogCacheAsync(storage);
        await RefreshCatalogAsync(storage);

        await RefreshShiftAsync();
        await RefreshHeldCountAsync();
        Notify();
    }

    private async Task LoadCatalogCacheAsync(IJSObjectReference? storage)
    {
        if (storage is null) return;
        try
        {
            var cached = await storage.InvokeAsync<string?>("loadKv", "catalog_cache");
            if (string.IsNullOrWhiteSpace(cached)) return;

            var dto = JsonSerializer.Deserialize<CatalogSyncDto>(cached, JsonOpts);
            if (dto is null) return;

            PriceLists = dto.PriceLists ?? new List<PriceListDto>();
            CachedCatalog = dto.Items ?? new List<ItemDto>();
            ActivePriceList ??= PriceLists.FirstOrDefault(p => p.IsDefault) ?? PriceLists.FirstOrDefault();
        }
        catch
        {
            // A corrupt or unavailable local cache must not stop the application boot.
        }
    }

    public async Task RefreshCatalogAsync()
    {
        var storage = await GetStorageAsync();
        await RefreshCatalogAsync(storage);
    }

    private async Task RefreshCatalogAsync(IJSObjectReference? storage)
    {
        if (IsCatalogRefreshing) return;
        IsCatalogRefreshing = true;
        CatalogLoadMessage = null;
        Notify();

        try
        {
            var syncRes = await _api.SyncCatalogAsync();
            if (syncRes.Ok && syncRes.Data is not null)
            {
                IsOffline = false;
                PriceLists = syncRes.Data.PriceLists ?? new List<PriceListDto>();
                CachedCatalog = syncRes.Data.Items ?? new List<ItemDto>();
                ActivePriceList = PriceLists.FirstOrDefault(p => p.Id == ActivePriceList?.Id)
                    ?? PriceLists.FirstOrDefault(p => p.IsDefault)
                    ?? PriceLists.FirstOrDefault();

                if (storage is not null)
                {
                    try
                    {
                        await storage.InvokeVoidAsync("saveKv", "catalog_cache", JsonSerializer.Serialize(syncRes.Data, JsonOpts));
                    }
                    catch
                    {
                        CatalogLoadMessage = "تم تحميل الأصناف، لكن تعذر حفظ نسخة أوفلاين على هذا الجهاز.";
                    }
                }
            }
            else
            {
                IsOffline = syncRes.IsNetworkError;
                if (CachedCatalog.Count == 0)
                    await LoadCatalogCacheAsync(storage);

                if (CachedCatalog.Count > 0)
                {
                    CatalogLoadMessage = $"{DescribeCatalogFailure(syncRes)} بنعرض آخر نسخة محفوظة من الأصناف؛ البيانات المحلية لم تُحذف.";
                }
                else
                {
                    CatalogLoadMessage = DescribeCatalogFailure(syncRes);
                }
            }
        }
        catch (Exception ex)
        {
            IsOffline = true;
            if (CachedCatalog.Count == 0)
                await LoadCatalogCacheAsync(storage);
            CatalogLoadMessage = CachedCatalog.Count > 0
                ? "حصل خطأ أثناء تحديث الأصناف؛ بنعرض آخر نسخة محفوظة ولم نحذفها. راجع الاتصال والسيرفر ثم أعد المحاولة."
                : "حصل خطأ أثناء تحميل الأصناف. راجع الاتصال وصلاحية items.view وإعدادات API ثم أعد المحاولة.";
        }
        finally
        {
            IsCatalogRefreshing = false;
            Notify();
        }
    }

    private static string DescribeCatalogFailure(ApiCallResult<CatalogSyncDto> result)
    {
        if (result.IsNetworkError)
            return "لا يوجد اتصال بالسيرفر. اتصل بالإنترنت أو افتح التطبيق على نفس شبكة المحل ثم أعد المحاولة.";

        var problem = result.Problem;
        if (problem is null)
            return "لم يصل رد مفهوم من السيرفر. أعد المحاولة، وإذا تكرر العطل راجع سجل السيرفر.";

        return problem.Status switch
        {
            401 => "انتهت جلسة الدخول أو رمز الدخول غير صالح. سجّل الخروج ثم الدخول مرة أخرى.",
            403 => "السيرفر رفض عرض الأصناف (403). راجع صلاحية items.view وربط المستخدم بالمحل والفرع.",
            404 => "مسار مزامنة الأصناف غير موجود (404). راجع عنوان API وإصدار السيرفر المنشور.",
            429 => "طلبات كثيرة في وقت قصير (429). انتظر قليلًا ثم أعد المحاولة.",
            >= 500 => $"السيرفر واجه خطأ داخلي ({problem.Status}). راجع سجل API لمعرفة السبب.",
            _ => string.IsNullOrWhiteSpace(problem.Detail)
                ? $"تعذر تحميل الأصناف ({problem.Status}) — {problem.Title} [{problem.Code}]."
                : $"تعذر تحميل الأصناف ({problem.Status}) — {problem.Detail} [{problem.Code}]."
        };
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
        if (Branding is null || string.IsNullOrWhiteSpace(Branding.PrimaryColor)) return;
        try
        {
            var module = await _js.InvokeAsync<IJSObjectReference>("import", "./js/storage.js");
            try
            {
                await module.InvokeAsync<bool>("setBrandPrimary", Branding.PrimaryColor);
            }
            finally
            {
                await module.DisposeAsync();
            }
        }
        catch
        {
            // Keep the default accessible theme when local browser storage is unavailable.
        }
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
            try
            {
                var themeUserKey = session?.User.Id.ToString() ?? "guest";
                Theme = await storage.InvokeAsync<string>("getUserTheme", themeUserKey) ?? "light";
            }
            catch { }
        }
        Notify();
    }

    public async Task ToggleThemeAsync()
    {
        var next = Theme == "dark" ? "light" : "dark";
        var storage = await GetStorageAsync();
        if (storage is not null)
        {
            try
            {
                var themeUserKey = CurrentSession?.User.Id.ToString() ?? "guest";
                Theme = await storage.InvokeAsync<string>("setUserTheme", themeUserKey, next);
            }
            catch { Theme = next; }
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
            try
            {
                await EnqueueOutboxAsync(req);
                ClearCart();
                ShowToast("تم حفظ الفاتورة محليًا وهتتزامن لما النت يرجع.", "warning");
                return result;
            }
            catch (Exception ex)
            {
                // CRITICAL: Do NOT clear cart or report success if IndexedDB save failed!
                var msg = $"تعذر حفظ الفاتورة محليًا — السلة ما اتمسحتش: {ex.Message}";
                ShowToast(msg, "danger");
                return new(false, null, new ApiProblem("local", msg, 500, "OUTBOX_SAVE_FAILED"));
            }
        }
        return result;
    }

    public async Task ReloadOutboxAsync()
    {
        var storage = await GetStorageAsync();
        if (storage is null) return;
        var items = await storage.InvokeAsync<JsonElement[]>("getOutboxAll");
        var list = new List<OutboxEntryView>();
        if (items is not null)
        {
            foreach (var item in items)
            {
                var key = item.TryGetProperty("idempotencyKey", out var kp) ? kp.GetString() ?? "" : "";
                var status = item.TryGetProperty("status", out var sp) ? sp.GetString() ?? "Pending" : "Pending";
                var payloadJson = item.TryGetProperty("payloadJson", out var pp) ? pp.GetString() ?? "" : "";
                var errCode = item.TryGetProperty("errorCode", out var ec) && ec.ValueKind == JsonValueKind.String ? ec.GetString() : null;
                var errMsg = item.TryGetProperty("errorMessage", out var em) && em.ValueKind == JsonValueKind.String ? em.GetString() : null;
                var attempts = item.TryGetProperty("attempts", out var ap) && ap.TryGetInt32(out var av) ? av : 0;
                long createdAtMs = item.TryGetProperty("createdAt", out var cp) && cp.TryGetInt64(out var cv) ? cv : 0;
                long? lastAttemptMs = item.TryGetProperty("lastAttemptAt", out var lap) && lap.TryGetInt64(out var lav) ? lav : null;
                var saleId = item.TryGetProperty("serverSaleId", out var sid) && sid.ValueKind == JsonValueKind.String ? sid.GetString() : null;
                var invNum = item.TryGetProperty("invoiceNumber", out var inv) && inv.ValueKind == JsonValueKind.String ? inv.GetString() : null;

                long totalPiasters = 0;
                int lineCount = 0;
                try
                {
                    var req = JsonSerializer.Deserialize<CreateSaleRequest>(payloadJson, JsonOpts);
                    if (req is not null)
                    {
                        lineCount = req.Lines.Count;
                        totalPiasters = Math.Max(0, req.Lines.Sum(l => (long)Math.Round(l.Quantity * l.UnitPricePiasters, MidpointRounding.AwayFromZero) - l.DiscountPiasters) - req.InvoiceDiscountPiasters);
                    }
                }
                catch { }

                list.Add(new OutboxEntryView(
                    key, status, lineCount, totalPiasters, errCode, errMsg, attempts,
                    createdAtMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(createdAtMs) : DateTimeOffset.UtcNow,
                    lastAttemptMs.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(lastAttemptMs.Value) : null,
                    saleId, invNum));
            }
        }
        OutboxEntries = list;
        PendingOutboxCount = list.Count(x => x.Status is "Pending" or "RetryableError" or "Syncing");
        RejectedOutboxCount = list.Count(x => x.Status == "Rejected");
        Notify();
    }

    private async Task EnqueueOutboxAsync(CreateSaleRequest req)
    {
        var storage = await GetStorageAsync();
        if (storage is null)
            throw new InvalidOperationException("وحدة التخزين المحلي غير متاحة");
        var key = req.IdempotencyKey ?? Guid.NewGuid();
        var normalizedReq = req.IdempotencyKey.HasValue ? req : req with { IdempotencyKey = key };
        var json = JsonSerializer.Serialize(normalizedReq, JsonOpts);
        await storage.InvokeVoidAsync("enqueueOutbox", key.ToString(), json, "Pending");
        await ReloadOutboxAsync();
    }

    [JSInvokable]
    public async Task OnBrowserConnectivityChanged(bool online)
    {
        IsOffline = !online;
        Notify();
        if (online && PendingOutboxCount > 0)
            await TrySyncOutboxAsync();
    }

    public async Task RetryOutboxItemAsync(string idempotencyKey)
    {
        var storage = await GetStorageAsync();
        if (storage is null) return;
        await storage.InvokeVoidAsync("updateOutbox", idempotencyKey, new { status = "Pending", errorCode = (string?)null, errorMessage = (string?)null });
        await ReloadOutboxAsync();
        await TrySyncOutboxAsync();
    }

    public async Task RemoveOutboxItemAsync(string idempotencyKey)
    {
        var storage = await GetStorageAsync();
        if (storage is null) return;
        await storage.InvokeVoidAsync("removeOutbox", idempotencyKey);
        await ReloadOutboxAsync();
    }

    public async Task TrySyncOutboxAsync()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            var storage = await GetStorageAsync();
            if (storage is null) return;
            var items = await storage.InvokeAsync<JsonElement[]>("getOutboxAll");
            if (items is null || items.Length == 0)
            {
                await ReloadOutboxAsync();
                return;
            }

            // Only sync Pending / RetryableError items; NEVER auto-retry Rejected business errors
            var batch = new List<(string Key, CreateSaleRequest Req, int Attempts)>();
            foreach (var item in items)
            {
                var status = item.TryGetProperty("status", out var sp) ? sp.GetString() ?? "Pending" : "Pending";
                var id = item.TryGetProperty("idempotencyKey", out var kp) ? kp.GetString() : null;
                var payloadJson = item.TryGetProperty("payloadJson", out var pp) ? pp.GetString() : null;
                if (status == "Syncing")
                {
                    var lastAttemptMs = item.TryGetProperty("lastAttemptAt", out var lap) && lap.TryGetInt64(out var lav) ? lav : 0;
                    var staleBefore = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeMilliseconds();
                    if (lastAttemptMs > staleBefore) continue; // another tab may still be syncing it
                    status = "RetryableError";
                    if (!string.IsNullOrWhiteSpace(id))
                        await storage.InvokeVoidAsync("updateOutbox", id, new { status, errorCode = "INTERRUPTED_SYNC", errorMessage = "انقطعت محاولة المزامنة السابقة؛ سيتم إعادة المحاولة بنفس رقم التتبع" });
                }
                if (status is not ("Pending" or "RetryableError")) continue;
                var attempts = item.TryGetProperty("attempts", out var ap) && ap.TryGetInt32(out var av) ? av : 0;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(payloadJson)) continue;
                try
                {
                    var req = JsonSerializer.Deserialize<CreateSaleRequest>(payloadJson, JsonOpts);
                    if (req is not null && batch.Count < 500)
                        batch.Add((id, req, attempts));
                }
                catch
                {
                    await storage.InvokeVoidAsync("updateOutbox", id, new
                    {
                        status = "Rejected",
                        errorCode = "CORRUPT_PAYLOAD",
                        errorMessage = "بيانات الفاتورة المحلية تالفة",
                        lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    });
                }
            }

            if (batch.Count == 0)
            {
                await ReloadOutboxAsync();
                return;
            }

            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var b in batch)
                await storage.InvokeVoidAsync("updateOutbox", b.Key, new { status = "Syncing", attempts = b.Attempts + 1, lastAttemptAt = nowMs });

            var syncRes = await _api.SyncSalesAsync(batch.Select(b => b.Req).ToList());
            if (syncRes.Ok && syncRes.Data is not null)
            {
                IsOffline = false;
                // The API processes at most 500 entries per request. If its response
                // does not account for the entire batch, keep every local record rather
                // than assuming missing acknowledgements were accepted.
                if (syncRes.Data.Accepted.Count + syncRes.Data.Rejected.Count != batch.Count)
                {
                    foreach (var b in batch)
                    {
                        await storage.InvokeVoidAsync("updateOutbox", b.Key, new
                        {
                            status = "RetryableError",
                            errorCode = "SYNC_ACK_MISMATCH",
                            errorMessage = "رد السيرفر لم يؤكد نتيجة كل الفواتير؛ تم الاحتفاظ بها محليًا بأمان",
                            lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        });
                    }
                    await ReloadOutboxAsync();
                    ShowToast("رد المزامنة غير مكتمل — تم الاحتفاظ بالفواتير المحلية دون حذف", "danger");
                    return;
                }

                var rejectedByKey = syncRes.Data.Rejected
                    .Where(r => r.IdempotencyKey.HasValue)
                    .ToDictionary(r => r.IdempotencyKey!.Value.ToString(), r => r, StringComparer.OrdinalIgnoreCase);

                int synced = 0;
                int rejected = 0;
                foreach (var b in batch)
                {
                    if (rejectedByKey.TryGetValue(b.Key, out var rej))
                    {
                        await storage.InvokeVoidAsync("updateOutbox", b.Key, new
                        {
                            status = "Rejected",
                            errorCode = rej.Code,
                            errorMessage = rej.MessageAr,
                            lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        });
                        rejected++;
                    }
                    else
                    {
                        await storage.InvokeVoidAsync("removeOutbox", b.Key);
                        synced++;
                    }
                }

                await ReloadOutboxAsync();
                if (synced > 0) ShowToast($"تمت مزامنة {synced} فاتورة بنجاح", "success");
                if (rejected > 0) ShowToast($"تم رفض {rejected} فاتورة — راجع شاشة المزامنة", "danger");
            }
            else if (syncRes.IsNetworkError)
            {
                IsOffline = true;
                foreach (var b in batch)
                {
                    await storage.InvokeVoidAsync("updateOutbox", b.Key, new
                    {
                        status = "RetryableError",
                        errorCode = "OFFLINE",
                        errorMessage = "مفيش اتصال بالسيرفر حاليًا",
                        lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    });
                }
                await ReloadOutboxAsync();
            }
            else
            {
                var errMsg = syncRes.Problem?.Title ?? "تعذر المزامنة مؤقتًا";
                var errCode = syncRes.Problem?.Code ?? "SYNC_ERROR";
                var nextStatus = (syncRes.Problem?.Status ?? 0) is >= 500 or 429 or 408 ? "RetryableError" : "Rejected";
                foreach (var b in batch)
                {
                    await storage.InvokeVoidAsync("updateOutbox", b.Key, new
                    {
                        status = nextStatus,
                        errorCode = errCode,
                        errorMessage = errMsg,
                        lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    });
                }
                await ReloadOutboxAsync();
            }
        }
        finally { _syncing = false; }
    }

    /// <summary>
    /// Offline barcode lookup supporting factory barcodes and variable-weight/price scale labels.
    /// </summary>
    public BarcodeLookupResultDto LookupBarcodeOffline(string rawBarcode, Rafea.Shared.Barcode.ScaleBarcodeSettings? scaleSettings = null)
    {
        var clean = (rawBarcode ?? string.Empty).Trim();
        var exact = CachedCatalog.FirstOrDefault(i => i.Barcodes.Any(b => string.Equals(b.Barcode, clean, StringComparison.OrdinalIgnoreCase)));
        if (exact is not null)
        {
            var bc = exact.Barcodes.First(b => string.Equals(b.Barcode, clean, StringComparison.OrdinalIgnoreCase));
            var basePrice = GetPriceForList(ActivePriceList?.Kind, exact.Prices.RetailPiasters, exact.Prices.HalfWholesalePiasters, exact.Prices.WholesalePiasters);
            var unitPrice = (long)Math.Round(basePrice * bc.UnitFactor, MidpointRounding.AwayFromZero);
            return new BarcodeLookupResultDto(true, clean, bc.Type, false, exact, bc.UnitName ?? exact.BaseUnit, bc.UnitFactor, unitPrice, 1m, unitPrice, false, null, null, null);
        }

        // Try scale barcode parser for variable-weight/price labels
        var parsed = Rafea.Shared.Barcode.BarcodeEngine.Parse(clean, scaleSettings ?? new Rafea.Shared.Barcode.ScaleBarcodeSettings());
        if (parsed.IsScaleBarcode && (!string.IsNullOrWhiteSpace(parsed.PluCode) || !string.IsNullOrWhiteSpace(parsed.AlternatePluCode)))
        {
            var item = CachedCatalog.FirstOrDefault(i => i.Barcodes.Any(b =>
                b.Type == "ScalePlu" &&
                (string.Equals(b.Barcode, parsed.PluCode, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(b.Barcode, parsed.AlternatePluCode, StringComparison.OrdinalIgnoreCase))));
            if (item is not null)
            {
                var kiloPrice = GetPriceForList(ActivePriceList?.Kind, item.Prices.RetailPiasters, item.Prices.HalfWholesalePiasters, item.Prices.WholesalePiasters);
                decimal qty = 1m;
                long lineTotal = kiloPrice;
                if (parsed.ScaleModeUsed == Rafea.Shared.Barcode.ScaleMode.Weight && parsed.EmbeddedValue.HasValue)
                {
                    qty = parsed.EmbeddedValue.Value / 1000m;
                    lineTotal = (long)Math.Round(qty * kiloPrice, MidpointRounding.AwayFromZero);
                }
                else if (parsed.ScaleModeUsed == Rafea.Shared.Barcode.ScaleMode.Price && parsed.EmbeddedValue.HasValue)
                {
                    lineTotal = parsed.EmbeddedValue.Value;
                    qty = kiloPrice > 0 ? Math.Round((decimal)lineTotal / kiloPrice, 3, MidpointRounding.AwayFromZero) : 0m;
                }
                return new BarcodeLookupResultDto(true, clean, "ScalePlu", true, item, item.BaseUnit, 1m, kiloPrice, qty, lineTotal, false, null, null, null);
            }
        }

        return new BarcodeLookupResultDto(false, clean, "Unknown", false, null, "قطعة", 1m, 0, 1m, 0, false, null, "ITEM_NOT_FOUND", "الباركود غير موجود في الكاش المحلي");
    }

    private bool _syncing, _autoSync;

    private async Task AutoSyncAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync())
            if (PendingOutboxCount > 0)
                try { await TrySyncOutboxAsync(); } catch { }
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
        try { _ = _js.InvokeVoidAsync("rafeaFeedback.notify", kind); } catch { }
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

public sealed record OutboxEntryView(
    string IdempotencyKey,
    string Status,
    int LineCount,
    long TotalPiasters,
    string? ErrorCode,
    string? ErrorMessage,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastAttemptAt,
    string? ServerSaleId,
    string? InvoiceNumber);
