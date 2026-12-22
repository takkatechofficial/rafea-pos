using System.Net.Http.Json;
using System.Text.Json;
using Rafea.Shared.Dtos;

namespace Rafea.Web.Services;

public sealed record ApiCallResult<T>(bool Ok, T? Data, ApiProblem? Problem = null, bool IsNetworkError = false);

public sealed class RafeaApiClient
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private string? _accessToken;

    public RafeaApiClient(HttpClient http)
    {
        _http = http;
    }

    public void SetAccessToken(string? token)
    {
        _accessToken = string.IsNullOrWhiteSpace(token) ? null : token;
    }

    public async Task<ApiCallResult<List<CategoryDto>>> GetCategoriesAsync()
        => await GetAsync<List<CategoryDto>>("api/v1/categories");

    public async Task<ApiCallResult<List<PriceListDto>>> GetPriceListsAsync()
        => await GetAsync<List<PriceListDto>>("api/v1/price-lists");

    public async Task<ApiCallResult<PagedResult<ItemDto>>> GetItemsAsync(
        string? search = null,
        Guid? categoryId = null,
        string? filter = null,
        int page = 1,
        int pageSize = 50)
    {
        var qs = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        if (categoryId.HasValue && categoryId.Value != Guid.Empty) qs.Add($"categoryId={categoryId}");
        if (!string.IsNullOrWhiteSpace(filter)) qs.Add($"filter={Uri.EscapeDataString(filter)}");
        return await GetAsync<PagedResult<ItemDto>>("api/v1/items?" + string.Join("&", qs));
    }

    public async Task<ApiCallResult<BarcodeLookupResultDto>> LookupBarcodeAsync(
        string barcode,
        Guid? priceListId = null,
        string scaleMode = "weight",
        int prefixLength = 1)
    {
        var url = $"api/v1/items/lookup/{Uri.EscapeDataString(barcode)}?scaleMode={scaleMode}&prefixLength={prefixLength}";
        if (priceListId.HasValue) url += $"&priceListId={priceListId}";
        return await GetAsync<BarcodeLookupResultDto>(url);
    }

    public async Task<ApiCallResult<ItemDto>> CreateItemAsync(CreateItemRequest req)
        => await SendAsync<ItemDto>(HttpMethod.Post, "api/v1/items", req);

    public async Task<ApiCallResult<ItemDto>> UpdateItemAsync(Guid id, UpdateItemRequest req)
        => await SendAsync<ItemDto>(HttpMethod.Put, $"api/v1/items/{id}", req);

    public async Task<ApiCallResult<ItemDto>> AddBarcodeAsync(Guid itemId, AddBarcodeRequest req)
        => await SendAsync<ItemDto>(HttpMethod.Post, $"api/v1/items/{itemId}/barcodes", req);

    public async Task<ApiCallResult<SaleResponseDto>> CreateSaleAsync(CreateSaleRequest req)
    {
        var key = req.IdempotencyKey ?? Guid.NewGuid();
        var msg = new HttpRequestMessage(HttpMethod.Post, "api/v1/sales")
        {
            Content = JsonContent.Create(req, options: JsonOpts)
        };
        msg.Headers.Add("Idempotency-Key", key.ToString());
        return await ExecuteAsync<SaleResponseDto>(msg);
    }

    public async Task<ApiCallResult<SaleResponseDto>> SendWhatsAppAsync(Guid saleId, string phone)
        => await SendAsync<SaleResponseDto>(HttpMethod.Post, $"api/v1/sales/{saleId}/whatsapp", new SendWhatsAppRequest(phone));

    public async Task<ApiCallResult<SaleResponseDto>> VoidSaleAsync(Guid saleId, string reason)
        => await SendAsync<SaleResponseDto>(HttpMethod.Post, $"api/v1/sales/{saleId}/void", new VoidSaleRequest(reason));

    public async Task<ApiCallResult<SyncSalesResponseDto>> SyncSalesAsync(List<CreateSaleRequest> sales)
        => await SendAsync<SyncSalesResponseDto>(HttpMethod.Post, "api/v1/sync/sales", new SyncSalesRequest(sales));

    public async Task<ApiCallResult<CatalogSyncDto>> SyncCatalogAsync()
        => await GetAsync<CatalogSyncDto>("api/v1/sync/catalog");

    public async Task<ApiCallResult<List<HeldSaleDto>>> GetHeldSalesAsync()
        => await GetAsync<List<HeldSaleDto>>("api/v1/held-sales");

    public async Task<ApiCallResult<HeldSaleDto>> HoldSaleAsync(HoldSaleRequest req)
        => await SendAsync<HeldSaleDto>(HttpMethod.Post, "api/v1/held-sales", req);

    public async Task<ApiCallResult<object>> DeleteHeldSaleAsync(Guid id)
        => await SendAsync<object>(HttpMethod.Delete, $"api/v1/held-sales/{id}", null);

    public async Task<ApiCallResult<ShiftSummaryDto>> GetCurrentShiftAsync()
        => await GetAsync<ShiftSummaryDto>("api/v1/shifts/current");

    public async Task<ApiCallResult<ShiftSummaryDto>> OpenShiftAsync(OpenShiftRequest req)
        => await SendAsync<ShiftSummaryDto>(HttpMethod.Post, "api/v1/shifts/open", req);

    public async Task<ApiCallResult<ShiftSummaryDto>> CloseShiftAsync(Guid id, CloseShiftRequest req)
        => await SendAsync<ShiftSummaryDto>(HttpMethod.Post, $"api/v1/shifts/{id}/close", req);

    // --- Auth & Manager PIN ---
    public async Task<ApiCallResult<LoginResponseDto>> LoginAsync(LoginRequest req)
        => await SendAsync<LoginResponseDto>(HttpMethod.Post, "api/v1/auth/login", req);

    public async Task<ApiCallResult<ElevateResponseDto>> ElevateAsync(ElevatePermissionRequest req)
        => await SendAsync<ElevateResponseDto>(HttpMethod.Post, "api/v1/auth/elevate", req);

    public async Task<ApiCallResult<object>> LogoutAsync(Guid deviceId)
        => await SendAsync<object>(HttpMethod.Post, $"api/v1/auth/logout?deviceId={deviceId}", null);

    // --- Float & Change Warning ---
    public async Task<ApiCallResult<List<DenominationCountDto>>> GetDenominationsAsync()
        => await GetAsync<List<DenominationCountDto>>("api/v1/denominations");

    public async Task<ApiCallResult<ShiftFloatStatusDto>> GetShiftFloatAsync(Guid shiftId)
        => await GetAsync<ShiftFloatStatusDto>($"api/v1/shifts/{shiftId}/float");

    public async Task<ApiCallResult<ChangeCheckResultDto>> CheckChangeAsync(Guid shiftId, long amountPiasters)
        => await GetAsync<ChangeCheckResultDto>($"api/v1/shifts/{shiftId}/change-check?amount={amountPiasters}");

    public async Task<ApiCallResult<ShiftSummaryDto>> OpenShiftWithFloatAsync(OpenShiftWithFloatRequest req)
        => await SendAsync<ShiftSummaryDto>(HttpMethod.Post, "api/v1/shifts/open-with-float", req);

    public async Task<ApiCallResult<ShiftSummaryDto>> CloseShiftWithFloatAsync(Guid shiftId, CloseShiftWithFloatRequest req)
        => await SendAsync<ShiftSummaryDto>(HttpMethod.Post, $"api/v1/shifts/{shiftId}/close-with-float", req);

    public async Task<ApiCallResult<List<ChangeRequestDto>>> GetChangeRequestsAsync()
        => await GetAsync<List<ChangeRequestDto>>("api/v1/change-requests");

    public async Task<ApiCallResult<ChangeRequestDto>> CreateChangeRequestAsync(CreateChangeRequestDto req)
        => await SendAsync<ChangeRequestDto>(HttpMethod.Post, "api/v1/change-requests", req);

    public async Task<ApiCallResult<ChangeRequestDto>> DeliverChangeRequestAsync(Guid id)
        => await SendAsync<ChangeRequestDto>(HttpMethod.Post, $"api/v1/change-requests/{id}/deliver", null);

    // --- Returns ---
    public async Task<ApiCallResult<PagedResult<SaleResponseDto>>> GetSalesAsync(int page = 1, int pageSize = 20)
        => await GetAsync<PagedResult<SaleResponseDto>>($"api/v1/sales?page={page}&pageSize={pageSize}");

    public async Task<ApiCallResult<SaleResponseDto>> GetSaleByIdAsync(Guid id)
        => await GetAsync<SaleResponseDto>($"api/v1/sales/{id}");

    public async Task<ApiCallResult<SaleReturnDto>> CreateReturnAsync(CreateReturnRequest req)
        => await SendAsync<SaleReturnDto>(HttpMethod.Post, "api/v1/returns", req);

    // --- Inventory, Batches & Stock Counts ---
    public async Task<ApiCallResult<List<StockLevelDto>>> GetStockLevelsAsync(string? filter = null)
        => await GetAsync<List<StockLevelDto>>("api/v1/stock" + (string.IsNullOrEmpty(filter) ? "" : $"?filter={filter}"));

    public async Task<ApiCallResult<List<StockMovementDto>>> GetStockMovementsAsync()
        => await GetAsync<List<StockMovementDto>>("api/v1/stock/movements");

    public async Task<ApiCallResult<List<ItemBatchDto>>> GetBatchesAsync(bool expiringOnly = false)
        => await GetAsync<List<ItemBatchDto>>($"api/v1/stock/batches?expiringOnly={expiringOnly}");

    public async Task<ApiCallResult<object>> AdjustStockAsync(AdjustStockRequest req)
        => await SendAsync<object>(HttpMethod.Post, "api/v1/stock/adjust", req);

    public async Task<ApiCallResult<object>> RecordWastageAsync(CreateWastageRequest req)
        => await SendAsync<object>(HttpMethod.Post, "api/v1/stock/wastage", req);

    public async Task<ApiCallResult<List<StockCountDto>>> GetStockCountsAsync()
        => await GetAsync<List<StockCountDto>>("api/v1/stock/counts");

    public async Task<ApiCallResult<StockCountDto>> CreateStockCountAsync(CreateStockCountRequest req)
        => await SendAsync<StockCountDto>(HttpMethod.Post, "api/v1/stock/counts", req);

    public async Task<ApiCallResult<StockCountDto>> ApproveStockCountAsync(Guid id)
        => await SendAsync<StockCountDto>(HttpMethod.Post, $"api/v1/stock/counts/{id}/approve", null);

    // --- Purchasing & Customers ---
    public async Task<ApiCallResult<List<SupplierDto>>> GetSuppliersAsync()
        => await GetAsync<List<SupplierDto>>("api/v1/suppliers");

    public async Task<ApiCallResult<List<PurchaseOrderDto>>> GetPurchaseOrdersAsync()
        => await GetAsync<List<PurchaseOrderDto>>("api/v1/purchase-orders");

    public async Task<ApiCallResult<List<CustomerDto>>> GetCustomersAsync(string? search = null)
        => await GetAsync<List<CustomerDto>>("api/v1/customers" + (string.IsNullOrWhiteSpace(search) ? "" : $"?search={Uri.EscapeDataString(search)}"));

    public async Task<ApiCallResult<CustomerDto>> CreateCustomerAsync(CreateCustomerRequest req)
        => await SendAsync<CustomerDto>(HttpMethod.Post, "api/v1/customers", req);

    public async Task<ApiCallResult<CustomerDto>> RecordCustomerPaymentAsync(Guid id, CustomerPaymentRequest req)
        => await SendAsync<CustomerDto>(HttpMethod.Post, $"api/v1/customers/{id}/payment", req);

    // --- Online Store & Orders ---
    public async Task<ApiCallResult<PublicStoreDto>> GetPublicStoreAsync(string? search = null, Guid? categoryId = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        if (categoryId.HasValue && categoryId.Value != Guid.Empty) qs.Add($"categoryId={categoryId}");
        return await GetAsync<PublicStoreDto>("api/v1/public/store" + (qs.Count > 0 ? "?" + string.Join("&", qs) : ""));
    }

    public async Task<ApiCallResult<OnlineOrderDto>> CreatePublicOrderAsync(CreateOnlineOrderRequest req)
        => await SendAsync<OnlineOrderDto>(HttpMethod.Post, "api/v1/public/orders", req);

    public async Task<ApiCallResult<OnlineOrderDto>> UploadProofFileAsync(string trackingToken, byte[] bytes, string fileName, string contentType, string? transferRef)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "image/jpeg" : contentType);
        form.Add(fileContent, "file", string.IsNullOrWhiteSpace(fileName) ? "proof.jpg" : fileName);
        if (!string.IsNullOrWhiteSpace(transferRef))
            form.Add(new StringContent(transferRef), "transfer_reference");

        var msg = new HttpRequestMessage(HttpMethod.Post, $"api/v1/public/orders/{Uri.EscapeDataString(trackingToken)}/proof") { Content = form };
        var res = await ExecuteAsync<UploadProofApiResponse>(msg);
        return res.Ok && res.Data?.Order is not null
            ? new ApiCallResult<OnlineOrderDto>(true, res.Data.Order)
            : new ApiCallResult<OnlineOrderDto>(false, null, res.Problem, res.IsNetworkError);
    }

    public async Task<ApiCallResult<OnlineOrderDto>> TrackOrderAsync(string token)
        => await GetAsync<OnlineOrderDto>($"api/v1/public/orders/track/{Uri.EscapeDataString(token)}");

    public async Task<ApiCallResult<OnlineOrderDto>> TrackOrderByCodeAsync(string orderCode, string phoneLast4, DateOnly? orderDate = null)
        => await SendAsync<OnlineOrderDto>(HttpMethod.Post, "api/v1/public/orders/track", new TrackOrderByCodeRequest(orderCode, phoneLast4, orderDate));

    private sealed record UploadProofApiResponse(string Status, DateTimeOffset UploadedAt, int ReviewEtaHours, OnlineOrderDto? Order);

    public async Task<ApiCallResult<PrivacyActionResultDto>> SubmitPrivacyRequestAsync(PrivacyActionRequest req)
        => await SendAsync<PrivacyActionResultDto>(HttpMethod.Post, "api/v1/public/privacy/request", req);

    public async Task<ApiCallResult<List<OnlineOrderDto>>> GetOrdersAsync(string? status = null)
        => await GetAsync<List<OnlineOrderDto>>("api/v1/orders" + (string.IsNullOrEmpty(status) ? "" : $"?status={status}"));

    public async Task<ApiCallResult<string>> GetOrderProofDataUriAsync(Guid orderId)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"api/v1/orders/{orderId}/proof");
            if (!string.IsNullOrWhiteSpace(_accessToken))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                var text = await resp.Content.ReadAsStringAsync();
                ApiProblem? problem = null;
                try { problem = JsonSerializer.Deserialize<ApiProblem>(text, JsonOpts); } catch { }
                problem ??= new ApiProblem("error", "تعذر تحميل صورة إثبات الدفع", (int)resp.StatusCode, "PROOF_LOAD_FAILED");
                return new ApiCallResult<string>(false, null, problem);
            }

            var contentType = resp.Content.Headers.ContentType?.MediaType;
            if (string.IsNullOrWhiteSpace(contentType) || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return new ApiCallResult<string>(false, null, new ApiProblem("error", "نوع صورة الإثبات غير صالح", 415, "PROOF_TYPE_INVALID"));
            var bytes = await resp.Content.ReadAsByteArrayAsync();
            return new ApiCallResult<string>(true, $"data:{contentType};base64,{Convert.ToBase64String(bytes)}");
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<string>(false, null,
                new ApiProblem("offline", "مفيش اتصال بالسيرفر حاليًا", 0, "OFFLINE"), IsNetworkError: true);
        }
        catch (Exception ex)
        {
            return new ApiCallResult<string>(false, null,
                new ApiProblem("error", "تعذر تحميل صورة إثبات الدفع", 0, "CLIENT_ERROR", ex.Message));
        }
    }

    public async Task<ApiCallResult<OnlineOrderDto>> VerifyOrderPaymentAsync(Guid id)
        => await SendAsync<OnlineOrderDto>(HttpMethod.Post, $"api/v1/orders/{id}/verify-payment", null);

    public async Task<ApiCallResult<OnlineOrderDto>> RejectOrderPaymentAsync(Guid id, string reason)
        => await SendAsync<OnlineOrderDto>(HttpMethod.Post, $"api/v1/orders/{id}/reject", new RejectOrderRequest(reason));

    public async Task<ApiCallResult<OnlineOrderDto>> UpdateOrderStatusAsync(Guid id, string status)
        => await SendAsync<OnlineOrderDto>(HttpMethod.Post, $"api/v1/orders/{id}/status?status={status}", null);

    // --- Reports, Audit & Settings ---
    public async Task<ApiCallResult<DashboardReportDto>> GetDashboardAsync()
        => await GetAsync<DashboardReportDto>("api/v1/reports/dashboard");

    public async Task<ApiCallResult<SalesReportDto>> GetSalesReportAsync()
        => await GetAsync<SalesReportDto>("api/v1/reports/sales");

    public async Task<ApiCallResult<ChangeReportDto>> GetChangeReportAsync()
        => await GetAsync<ChangeReportDto>("api/v1/reports/change");

    public async Task<ApiCallResult<List<AuditLogDto>>> GetAuditLogsAsync()
        => await GetAsync<List<AuditLogDto>>("api/v1/audit");

    public async Task<ApiCallResult<StoreSettingsDto>> GetSettingsAsync()
        => await GetAsync<StoreSettingsDto>("api/v1/settings");

    public async Task<ApiCallResult<StoreSettingsDto>> UpdateSettingsAsync(StoreSettingsDto req)
        => await SendAsync<StoreSettingsDto>(HttpMethod.Put, "api/v1/settings", req);

    public async Task<ApiCallResult<List<SettingEntryDto>>> GetAllSettingsAsync()
        => await GetAsync<List<SettingEntryDto>>("api/v1/settings/all");

    public async Task<ApiCallResult<List<SettingEntryDto>>> UpdateSettingEntriesAsync(Dictionary<string, string> updates)
        => await SendAsync<List<SettingEntryDto>>(HttpMethod.Put, "api/v1/settings/entries", updates);

    public async Task<ApiCallResult<PublicBrandingDto>> GetPublicBrandingAsync()
        => await GetAsync<PublicBrandingDto>("api/v1/settings/public");

    public async Task<ApiCallResult<LogoUploadResponse>> UploadLogoAsync(byte[] bytes, string fileName, string contentType)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "image/png" : contentType);
        form.Add(fileContent, "file", string.IsNullOrWhiteSpace(fileName) ? "logo.png" : fileName);
        var msg = new HttpRequestMessage(HttpMethod.Post, "api/v1/settings/branding/logo") { Content = form };
        return await ExecuteAsync<LogoUploadResponse>(msg);
    }

    public sealed record LogoUploadResponse(string LogoUrl);

    private async Task<ApiCallResult<T>> GetAsync<T>(string url)
        => await ExecuteAsync<T>(new HttpRequestMessage(HttpMethod.Get, url));

    private async Task<ApiCallResult<T>> SendAsync<T>(HttpMethod method, string url, object? body)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: JsonOpts);
        return await ExecuteAsync<T>(req);
    }

    private async Task<ApiCallResult<T>> ExecuteAsync<T>(HttpRequestMessage req)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_accessToken) && !req.Headers.Contains("Authorization"))
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _accessToken);
            }
            using var resp = await _http.SendAsync(req);
            if (resp.IsSuccessStatusCode)
            {
                var data = await resp.Content.ReadFromJsonAsync<T>(JsonOpts);
                return new ApiCallResult<T>(true, data);
            }

            var text = await resp.Content.ReadAsStringAsync();
            ApiProblem? problem = null;
            try { problem = JsonSerializer.Deserialize<ApiProblem>(text, JsonOpts); } catch { }
            problem ??= new ApiProblem("error", "تعذر تنفيذ الطلب، جرّب تاني", (int)resp.StatusCode, "HTTP_ERROR", text);
            return new ApiCallResult<T>(false, default, problem);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<T>(false, default,
                new ApiProblem("offline", "مفيش اتصال بالسيرفر حاليًا", 0, "OFFLINE"), IsNetworkError: true);
        }
        catch (Exception ex)
        {
            return new ApiCallResult<T>(false, default,
                new ApiProblem("error", "حدث خطأ أثناء الاتصال، جرّب تاني", 0, "CLIENT_ERROR", ex.Message));
        }
    }
}
