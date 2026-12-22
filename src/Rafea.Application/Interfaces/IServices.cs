using Rafea.Application.Common;
using Rafea.Shared.Barcode;
using Rafea.Shared.Dtos;

namespace Rafea.Application.Interfaces;

public interface ICatalogService
{
    Task<List<CategoryDto>> GetCategoriesAsync(CancellationToken ct = default);
    Task<List<PriceListDto>> GetPriceListsAsync(CancellationToken ct = default);
    Task<PagedResult<ItemDto>> GetItemsAsync(
        string? search = null,
        Guid? categoryId = null,
        string? filter = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);
    Task<ItemDto?> GetItemByIdAsync(Guid id, CancellationToken ct = default);
    Task<AppResult<BarcodeLookupResultDto>> LookupBarcodeAsync(
        string rawBarcode,
        Guid? priceListId = null,
        ScaleBarcodeSettings? scaleSettings = null,
        CancellationToken ct = default);
    Task<AppResult<ItemDto>> CreateItemAsync(CreateItemRequest request, CancellationToken ct = default);
    Task<AppResult<ItemDto>> UpdateItemAsync(Guid id, UpdateItemRequest request, CancellationToken ct = default);
    Task<AppResult<ItemDto>> UpdateItemPriceAsync(Guid id, UpdateItemPriceRequest request, CancellationToken ct = default);
    Task<AppResult<ItemDto>> AddBarcodeAsync(Guid itemId, AddBarcodeRequest request, CancellationToken ct = default);
    Task<CatalogSyncDto> GetCatalogSyncAsync(DateTimeOffset? since = null, CancellationToken ct = default);
}

public interface ISaleService
{
    Task<AppResult<SaleResponseDto>> CreateSaleAsync(
        CreateSaleRequest request,
        Guid? headerIdempotencyKey = null,
        CancellationToken ct = default);
    Task<SaleResponseDto?> GetSaleByIdAsync(Guid id, CancellationToken ct = default);
    Task<PagedResult<SaleResponseDto>> GetSalesAsync(
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);
    Task<AppResult<SaleResponseDto>> VoidSaleAsync(Guid id, string reason, CancellationToken ct = default);
    Task<AppResult<SaleResponseDto>> SendWhatsAppAsync(Guid id, string customerPhone, CancellationToken ct = default);
    Task<SyncSalesResponseDto> SyncSalesAsync(SyncSalesRequest request, CancellationToken ct = default);
    Task<List<HeldSaleDto>> GetHeldSalesAsync(CancellationToken ct = default);
    Task<AppResult<HeldSaleDto>> HoldSaleAsync(HoldSaleRequest request, CancellationToken ct = default);
    Task<AppResult<bool>> DeleteHeldSaleAsync(Guid id, CancellationToken ct = default);
}

public interface IShiftService
{
    Task<ShiftSummaryDto?> GetCurrentShiftAsync(CancellationToken ct = default);
    Task<ShiftSummaryDto?> GetShiftSummaryAsync(Guid id, CancellationToken ct = default);
    Task<AppResult<ShiftSummaryDto>> OpenShiftAsync(OpenShiftRequest request, CancellationToken ct = default);
    Task<AppResult<ShiftSummaryDto>> CloseShiftAsync(Guid id, CloseShiftRequest request, CancellationToken ct = default);
}
