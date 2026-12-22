namespace Rafea.Shared.Dtos;

public sealed record ApiProblem(
    string Type,
    string Title,
    int Status,
    string Code,
    string? Detail = null,
    string? TraceId = null);

public sealed record PagedResult<T>(
    List<T> Items,
    int Page,
    int PageSize,
    int Total);

public sealed record CategoryDto(
    Guid Id,
    string NameAr,
    string? NameEn,
    int SortOrder,
    int ItemCount);

public sealed record PriceListDto(
    Guid Id,
    string Name,
    string Kind,
    bool IsDefault,
    bool IsAutoDerived);

public sealed record ItemBarcodeDto(
    Guid Id,
    string Barcode,
    string Type,
    decimal UnitFactor,
    string? UnitName);

public sealed record ItemUnitDto(
    Guid Id,
    string UnitName,
    decimal Factor,
    bool IsDefaultSale);

public sealed record ItemPriceSummaryDto(
    long RetailPiasters,
    long HalfWholesalePiasters,
    bool HalfWholesaleIsAutoDerived,
    long WholesalePiasters);

public sealed record ItemDto(
    Guid Id,
    string Code,
    string NameAr,
    string? NameEn,
    Guid? CategoryId,
    string CategoryNameAr,
    string BaseUnit,
    bool IsWeighed,
    bool RequiresBatch,
    bool IsReturnable,
    int? ShelfLifeDays,
    decimal ReorderLevel,
    long LastCostPiasters,
    decimal TaxRatePercent,
    string? PluCode,
    string? ImageUrl,
    bool IsActive,
    bool IsFavorite,
    decimal StockQuantity,
    bool IsExpired,
    ItemPriceSummaryDto Prices,
    List<ItemBarcodeDto> Barcodes,
    List<ItemUnitDto> Units,
    DateTimeOffset UpdatedAt);

public sealed record BarcodeLookupResultDto(
    bool Found,
    string CleanBarcode,
    string Format,
    bool IsScaleBarcode,
    ItemDto? Item,
    string UnitName,
    decimal UnitFactor,
    long UnitPricePiasters,
    decimal SuggestedQuantity,
    long SuggestedLineTotalPiasters,
    bool PriceIsAutoDerived,
    string? WarningAr,
    string? ErrorCode,
    string? ErrorMessageAr);

public sealed record CreateItemRequest(
    string NameAr,
    string? NameEn,
    string? Code,
    Guid? CategoryId,
    string BaseUnit,
    bool IsWeighed,
    bool RequiresBatch,
    int? ShelfLifeDays,
    decimal ReorderLevel,
    long LastCostPiasters,
    decimal TaxRatePercent,
    long RetailPricePiasters,
    long? HalfWholesalePricePiasters,
    long? WholesalePricePiasters,
    string? Barcode,
    string? BarcodeType,
    string? PluCode,
    decimal OpeningStock,
    bool IsFavorite);

public sealed record UpdateItemRequest(
    string NameAr,
    string? NameEn,
    Guid? CategoryId,
    string BaseUnit,
    bool IsWeighed,
    bool RequiresBatch,
    int? ShelfLifeDays,
    decimal ReorderLevel,
    long LastCostPiasters,
    decimal TaxRatePercent,
    long RetailPricePiasters,
    long? HalfWholesalePricePiasters,
    long? WholesalePricePiasters,
    bool IsActive,
    bool IsFavorite);

public sealed record AddBarcodeRequest(
    string Barcode,
    string Type = "Factory",
    decimal UnitFactor = 1m,
    string? UnitName = null);

public sealed record UpdateItemPriceRequest(
    long RetailPricePiasters,
    long? HalfWholesalePricePiasters,
    long? WholesalePricePiasters);

public sealed record SaleLineRequest(
    Guid ItemId,
    decimal Quantity,
    long UnitPricePiasters,
    long DiscountPiasters = 0,
    decimal UnitFactor = 1m,
    string? UnitName = null,
    string? Barcode = null,
    bool IsWeighed = false);

public sealed record SalePaymentRequest(
    string Method,
    long AmountPiasters,
    string? Reference = null);

public sealed record CreateSaleRequest(
    Guid? BranchId,
    Guid? ShiftId,
    Guid? DeviceId,
    Guid PriceListId,
    string? CustomerPhone,
    long InvoiceDiscountPiasters,
    List<SaleLineRequest> Lines,
    List<SalePaymentRequest> Payments,
    DateTimeOffset? ClientCreatedAt = null,
    Guid? IdempotencyKey = null);

public sealed record SaleLineResponseDto(
    Guid Id,
    Guid ItemId,
    string ItemNameAr,
    string UnitName,
    decimal UnitFactor,
    string? Barcode,
    decimal Quantity,
    long UnitPricePiasters,
    long DiscountPiasters,
    long LineTotalPiasters,
    long TaxPiasters,
    decimal TaxRatePercent,
    bool IsWeighed);

public sealed record SalePaymentResponseDto(
    string Method,
    long AmountPiasters,
    string? Reference);

public sealed record SaleResponseDto(
    Guid Id,
    string InvoiceNumber,
    Guid PriceListId,
    string PriceListName,
    string? CustomerPhone,
    long SubTotalPiasters,
    long DiscountTotalPiasters,
    long TaxTotalPiasters,
    long TotalPiasters,
    long PaidTotalPiasters,
    long ChangeDuePiasters,
    string Status,
    bool HasPriceMismatch,
    bool WasDuplicate,
    string WhatsAppStatus,
    DateTimeOffset CreatedAt,
    List<SaleLineResponseDto> Lines,
    List<SalePaymentResponseDto> Payments);

public sealed record HoldSaleRequest(
    string TempNumber,
    int ItemCount,
    long TotalPiasters,
    string PayloadJson);

public sealed record HeldSaleDto(
    Guid Id,
    string TempNumber,
    int ItemCount,
    long TotalPiasters,
    string PayloadJson,
    DateTimeOffset CreatedAt);

public sealed record ShiftSummaryDto(
    Guid Id,
    int ShiftNumber,
    string Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    long OpeningCashPiasters,
    long CashSalesPiasters,
    long CardSalesPiasters,
    long WalletSalesPiasters,
    long CreditSalesPiasters,
    long TotalSalesPiasters,
    long TotalTaxPiasters,
    long TotalDiscountPiasters,
    int SalesCount,
    long AverageSalePiasters,
    long ExpectedCashPiasters,
    long? CountedCashPiasters,
    long? DifferencePiasters);

public sealed record OpenShiftRequest(long OpeningCashPiasters, string? Notes = null);
public sealed record CloseShiftRequest(long CountedCashPiasters, string? Notes = null);
public sealed record VoidSaleRequest(string Reason);
public sealed record SendWhatsAppRequest(string CustomerPhone);

public sealed record CatalogSyncDto(
    string SyncToken,
    DateTimeOffset ServerTime,
    List<CategoryDto> Categories,
    List<PriceListDto> PriceLists,
    List<ItemDto> Items);

public sealed record SyncSalesRequest(List<CreateSaleRequest> Sales);

public sealed record SyncSalesResponseDto(
    List<SaleResponseDto> Accepted,
    List<SyncRejectedSaleDto> Rejected);

public sealed record SyncRejectedSaleDto(
    Guid? IdempotencyKey,
    string Code,
    string MessageAr);
