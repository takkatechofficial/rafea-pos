using Rafea.Application.Common;
using Rafea.Shared.Dtos;

namespace Rafea.Application.Interfaces;

public interface IReturnService
{
    Task<AppResult<SaleReturnDto>> CreateReturnAsync(CreateReturnRequest request, CancellationToken ct = default);
    Task<List<SaleReturnDto>> GetReturnsBySaleAsync(Guid saleId, CancellationToken ct = default);
}

public interface IInventoryService
{
    Task<List<StockLevelDto>> GetStockLevelsAsync(string? filter = null, CancellationToken ct = default);
    Task<List<StockMovementDto>> GetMovementsAsync(Guid? itemId = null, int take = 100, CancellationToken ct = default);
    Task<List<ItemBatchDto>> GetBatchesAsync(bool expiringOnly = false, CancellationToken ct = default);
    Task<AppResult<bool>> AdjustStockAsync(AdjustStockRequest request, CancellationToken ct = default);
    Task<AppResult<bool>> RecordWastageAsync(CreateWastageRequest request, CancellationToken ct = default);
    Task<List<StockCountDto>> GetStockCountsAsync(CancellationToken ct = default);
    Task<AppResult<StockCountDto>> CreateStockCountAsync(CreateStockCountRequest request, CancellationToken ct = default);
    Task<AppResult<StockCountDto>> SubmitCountLinesAsync(Guid countId, List<StockCountLineInput> lines, CancellationToken ct = default);
    Task<AppResult<StockCountDto>> ApproveStockCountAsync(Guid countId, CancellationToken ct = default);
}

public interface IPurchasingService
{
    Task<List<SupplierDto>> GetSuppliersAsync(CancellationToken ct = default);
    Task<AppResult<SupplierDto>> CreateSupplierAsync(CreateSupplierRequest request, CancellationToken ct = default);
    Task<List<PurchaseOrderDto>> GetPurchaseOrdersAsync(CancellationToken ct = default);
    Task<AppResult<PurchaseOrderDto>> CreatePurchaseOrderAsync(CreatePurchaseOrderRequest request, CancellationToken ct = default);
    Task<AppResult<GoodsReceiptDto>> ReceiveGoodsAsync(CreateGoodsReceiptRequest request, CancellationToken ct = default);
}

public interface ICustomerAndPromoService
{
    Task<List<CustomerDto>> GetCustomersAsync(string? search = null, CancellationToken ct = default);
    Task<AppResult<CustomerDto>> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken ct = default);
    Task<AppResult<CustomerDto>> RecordCustomerPaymentAsync(Guid customerId, CustomerPaymentRequest request, CancellationToken ct = default);
    Task<AppResult<CustomerDto>> ToggleOptOutAsync(Guid customerId, bool optOut, CancellationToken ct = default);
    Task<AppResult<PrivacyActionResultDto>> ProcessPublicPrivacyRequestAsync(PrivacyActionRequest request, CancellationToken ct = default);
    Task<List<PromotionDto>> GetPromotionsAsync(CancellationToken ct = default);
    Task<AppResult<PromotionDto>> CreatePromotionAsync(CreatePromotionRequest request, CancellationToken ct = default);
    Task<CouponValidationDto> ValidateCouponAsync(string code, long cartTotalPiasters, CancellationToken ct = default);
}

public interface IOnlineOrderService
{
    Task<PublicStoreDto> GetPublicStoreAsync(string? search = null, Guid? categoryId = null, CancellationToken ct = default);
    Task<AppResult<OnlineOrderDto>> CreatePublicOrderAsync(CreateOnlineOrderRequest request, CancellationToken ct = default);
    Task<AppResult<OnlineOrderDto>> UploadProofAsync(string orderCode, UploadProofRequest request, CancellationToken ct = default);
    Task<AppResult<OnlineOrderDto>> UploadProofFileAsync(string trackingToken, Stream fileStream, string fileName, long fileSize, string? transferRef, string storageRootPath, CancellationToken ct = default);
    Task<OnlineOrderDto?> TrackOrderAsync(string trackingToken, CancellationToken ct = default);
    Task<OnlineOrderDto?> TrackOrderByCodeAsync(string orderCode, string phoneLast4, DateOnly? orderDate = null, CancellationToken ct = default);
    Task<List<OnlineOrderDto>> GetOrdersAsync(string? status = null, CancellationToken ct = default);
    Task<AppResult<OnlineOrderDto>> VerifyPaymentAsync(Guid orderId, CancellationToken ct = default);
    Task<AppResult<OnlineOrderDto>> RejectPaymentAsync(Guid orderId, string reason, CancellationToken ct = default);
    Task<AppResult<OnlineOrderDto>> UpdateStatusAsync(Guid orderId, string status, CancellationToken ct = default);
    Task<int> CancelExpiredOrdersAsync(CancellationToken ct = default);
}

public interface IReportAndAdminService
{
    Task<DashboardReportDto> GetDashboardAsync(CancellationToken ct = default);
    Task<SalesReportDto> GetSalesReportAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default);
    Task<ChangeReportDto> GetChangeReportAsync(CancellationToken ct = default);
    Task<List<AuditLogDto>> GetAuditLogsAsync(int take = 50, CancellationToken ct = default);
    Task<StoreSettingsDto> GetSettingsAsync(CancellationToken ct = default);
    Task<StoreSettingsDto> UpdateSettingsAsync(StoreSettingsDto settings, CancellationToken ct = default);
    Task<List<SettingEntryDto>> GetAllSettingsAsync(CancellationToken ct = default);
    Task<List<SettingEntryDto>> UpdateSettingEntriesAsync(Dictionary<string, string> updates, CancellationToken ct = default);
    Task<PublicBrandingDto> GetPublicBrandingAsync(CancellationToken ct = default);
}
