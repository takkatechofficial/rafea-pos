namespace Rafea.Shared.Dtos;

// --- Returns ---
public sealed record ReturnLineInput(Guid SaleLineId, decimal Quantity);
public sealed record CreateReturnRequest(
    Guid SaleId,
    string Reason,
    string RefundMethod,
    List<ReturnLineInput> Lines,
    string? Notes = null,
    string? ElevatedToken = null);

public sealed record SaleReturnDto(
    Guid Id,
    Guid SaleId,
    string Reason,
    long TotalPiasters,
    string RefundMethod,
    DateTimeOffset CreatedAt,
    List<SaleReturnLineDto> Lines);

public sealed record SaleReturnLineDto(
    Guid ItemId,
    string ItemNameAr,
    decimal Quantity,
    long UnitPricePiasters,
    long LineTotalPiasters);

// --- Inventory & Batches ---
public sealed record StockLevelDto(
    Guid ItemId,
    string ItemNameAr,
    string BaseUnit,
    decimal Quantity,
    decimal ReservedQuantity,
    decimal ReorderLevel,
    long CostValuePiasters,
    long RetailValuePiasters,
    bool IsLowStock,
    bool IsWeighed = false);

public sealed record StockMovementDto(
    Guid Id,
    Guid ItemId,
    string ItemNameAr,
    string Type,
    decimal QuantityDelta,
    decimal QuantityBefore,
    decimal QuantityAfter,
    string ReferenceType,
    string? Note,
    string UserId,
    DateTimeOffset At);

public sealed record ItemBatchDto(
    Guid Id,
    Guid ItemId,
    string ItemNameAr,
    string BatchNumber,
    DateOnly? ExpiryDate,
    decimal Quantity,
    long CostPiasters,
    int? DaysToExpiry);

public sealed record AdjustStockRequest(Guid ItemId, decimal Delta, string Reason, string? Note = null);
public sealed record CreateWastageRequest(Guid ItemId, decimal Quantity, string Reason, string? Note = null);

public sealed record CreateStockCountRequest(string Name, bool Blind);
public sealed record StockCountLineInput(Guid ItemId, decimal CountedQty);
public sealed record StockCountLineDto(Guid ItemId, string ItemNameAr, decimal SystemQty, decimal CountedQty, decimal DiffQty, long DiffValuePiasters);
public sealed record StockCountDto(Guid Id, string Name, string Status, bool Blind, DateTimeOffset CreatedAt, List<StockCountLineDto> Lines);

// --- Suppliers & Purchasing ---
public sealed record SupplierDto(Guid Id, string Name, string Phone, string? WhatsApp, string? Address, int PaymentTermsDays, long BalancePiasters);
public sealed record CreateSupplierRequest(string Name, string Phone, string? WhatsApp = null, string? Address = null, int PaymentTermsDays = 0);

public sealed record PurchaseOrderLineInput(Guid ItemId, decimal Qty, long UnitCostPiasters);
public sealed record CreatePurchaseOrderRequest(Guid SupplierId, List<PurchaseOrderLineInput> Lines, string? Notes = null);
public sealed record PurchaseOrderLineDto(Guid ItemId, string ItemNameAr, decimal Qty, long UnitCostPiasters, decimal ReceivedQty);
public sealed record PurchaseOrderDto(Guid Id, Guid SupplierId, string SupplierName, string Number, string Status, long TotalPiasters, DateTimeOffset CreatedAt, List<PurchaseOrderLineDto> Lines);

public sealed record GoodsReceiptLineInput(Guid ItemId, decimal Qty, long UnitCostPiasters, string? BatchNumber = null, DateOnly? ExpiryDate = null);
public sealed record CreateGoodsReceiptRequest(Guid SupplierId, Guid? PurchaseOrderId, List<GoodsReceiptLineInput> Lines);
public sealed record GoodsReceiptDto(Guid Id, string Number, Guid SupplierId, DateTimeOffset ReceivedAt, int LineCount);

// --- Customers, Loyalty & Promotions ---
public sealed record CustomerDto(Guid Id, string Phone, string Name, long CreditLimitPiasters, long BalancePiasters, int Points, bool MarketingOptOut, Guid? PriceListId, long TotalSpentPiasters = 0, int SalesCount = 0);
public sealed record CreateCustomerRequest(string Phone, string Name, long CreditLimitPiasters = 50000, Guid? PriceListId = null);
public sealed record CustomerPaymentRequest(long AmountPiasters, string? Note = null);

public sealed record PromotionDto(Guid Id, string Name, string Type, long Value, string ValueKind, Guid? TargetItemId, long? MinCartPiasters, bool IsActive);
public sealed record CreatePromotionRequest(string Name, string Type, long Value, string ValueKind, Guid? TargetItemId = null, long? MinCartPiasters = null);
public sealed record CouponValidationDto(bool Valid, string Code, string DiscountKind, long Value, long DiscountPiasters, string? MessageAr);

// --- Online Store & Orders ---
public sealed record DeliveryZoneDto(Guid Id, string Name, long FeePiasters, long MinOrderPiasters, string EtaText);
public sealed record PublicStoreDto(
    string StoreName,
    string Phone,
    string TransferNumber,
    List<CategoryDto> Categories,
    List<DeliveryZoneDto> Zones,
    List<ItemDto> Items,
    string StoreTemplate = "premium-grid",
    string HeroTitle = "كل احتياجات بيتك في مكان واحد",
    string HeroSubtitle = "اطلب بسهولة واستلم من الفرع أو لباب البيت",
    string AccentColor = "#0D9488",
    bool ShowCategories = true,
    bool ShowOffers = true,
    bool ShowTrackOrder = true,
    bool ShowLogin = true);

public sealed record OnlineOrderLineInput(Guid ItemId, decimal Quantity);
public sealed record CreateOnlineOrderRequest(
    string CustomerName,
    string Phone,
    string Fulfilment,
    Guid? ZoneId,
    string? Address,
    string? Notes,
    List<OnlineOrderLineInput> Lines);

public sealed record PaymentProofDto(Guid Id, string FileUrl, string? TransactionRef, DateTimeOffset UploadedAt, string? VerifiedBy, string? RejectionReason);
public sealed record OrderStatusHistoryDto(string? FromStatus, string ToStatus, string ChangedBy, string? Note, DateTimeOffset At);
public sealed record OnlineOrderLineDto(Guid ItemId, string ItemNameAr, decimal Quantity, long UnitPricePiasters, long LineTotalPiasters);
public sealed record OnlineOrderDto(
    Guid Id,
    string Code,
    string CustomerName,
    string Phone,
    string? Address,
    string Fulfilment,
    long SubTotalPiasters,
    long DeliveryFeePiasters,
    long TotalPiasters,
    string Status,
    string TrackingToken,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    string? Notes,
    List<OnlineOrderLineDto> Lines,
    List<PaymentProofDto> Proofs,
    string? PaymentProofPath = null,
    string PaymentStatus = "AwaitingProof",
    string? DriverName = null,
    string? DriverPhone = null,
    List<OrderStatusHistoryDto>? History = null);

public sealed record TrackOrderByCodeRequest(string OrderCode, string PhoneLast4, DateOnly? OrderDate = null);
public sealed record RejectOrderRequest(string Reason);
public sealed record UploadProofRequest(string FileBase64OrName, string FileHash, string? TransactionRef = null);
public sealed record PrivacyActionRequest(string Phone, string ActionType, string? Note = null); // OptOut | DeleteData
public sealed record PrivacyActionResultDto(bool Ok, string MessageAr);

// --- Reports, Settings & Audit ---
public sealed record DashboardReportDto(
    long TodaySalesPiasters,
    long YesterdaySalesPiasters,
    int TodayCount,
    long AverageSalePiasters,
    long EstimatedProfitPiasters,
    int LowStockCount,
    int ExpiringSoonCount,
    int PendingOnlineOrdersCount);

public sealed record SalesReportRowDto(string Label, int Count, long TotalPiasters, long TaxPiasters);
public sealed record SalesReportDto(long TotalPiasters, long TaxTotalPiasters, int SalesCount, List<SalesReportRowDto> Rows);

public sealed record ChangeReportDto(
    int LowFloatEventsCount,
    int NoChangeEventsCount,
    int RequestsCount,
    double AverageWaitSeconds,
    List<ChangeRequestDto> RecentRequests);

public sealed record AuditLogDto(Guid Id, string UserId, string Action, string Entity, string? AfterJson, DateTimeOffset At);
public sealed record StoreSettingsDto(string StoreName, string Phone, string TransferNumber, decimal VatRate, bool EnableEtaReceipt);
public sealed record SettingEntryDto(string Key, string Value, string ValueType, string GroupName, string LabelAr, bool IsSecret, DateTimeOffset UpdatedAt);
public sealed record PublicBrandingDto(string StoreName, string LogoUrl, string PrimaryColor, string Theme);
