using Rafea.Domain.Common;
using Rafea.Domain.Enums;

namespace Rafea.Domain.Entities;

public class Tenant : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? LogoUrl { get; set; }
    public string? TaxNumber { get; set; }
    public string? CommercialRegister { get; set; }
    public string? Phone { get; set; }
    public string Currency { get; set; } = "EGP";
}

public class Branch : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Device : BaseEntity
{
    public Guid BranchId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string DeviceKey { get; set; } = string.Empty;
    public DateTimeOffset? LastSeenAt { get; set; }
    public string AppVersion { get; set; } = "1.0.0";
}

public class TaxRate : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public decimal Rate { get; set; }
    public bool IsIncludedInPrice { get; set; } = true;
}

public class Category : BaseEntity
{
    public Guid? ParentId { get; set; }
    public string NameAr { get; set; } = string.Empty;
    public string? NameEn { get; set; }
    public int SortOrder { get; set; }
}

public class Item : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string? NameEn { get; set; }
    public string SearchText { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }
    public string BaseUnit { get; set; } = "قطعة";
    public decimal TareWeight { get; set; }
    public bool IsWeighed { get; set; }
    public bool RequiresBatch { get; set; }
    public bool IsReturnable { get; set; } = true;
    public int? ShelfLifeDays { get; set; }
    public decimal ReorderLevel { get; set; } = 5;
    public long LastCostPiasters { get; set; }
    public Guid TaxRateId { get; set; }
    public TaxRate? TaxRate { get; set; }
    public string? PluCode { get; set; }
    public string? ImageUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsFavorite { get; set; }

    public List<ItemBarcode> Barcodes { get; set; } = new();
    public List<ItemUnit> Units { get; set; } = new();
    public List<ItemPrice> Prices { get; set; } = new();
}

public class ItemBarcode : BaseEntity
{
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }
    public string Barcode { get; set; } = string.Empty;
    public BarcodeType Type { get; set; } = BarcodeType.Factory;
    public decimal UnitFactor { get; set; } = 1m;
    public string? UnitName { get; set; }
}

public class ItemUnit : BaseEntity
{
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }
    public string UnitName { get; set; } = string.Empty;
    public decimal Factor { get; set; } = 1m;
    public bool IsDefaultSale { get; set; }
}

public class PriceList : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public PriceListKind Kind { get; set; }
    public bool IsDefault { get; set; }
    public bool IsAutoDerived { get; set; }
}

public class ItemPrice : BaseEntity
{
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }
    public Guid PriceListId { get; set; }
    public PriceList? PriceList { get; set; }
    public long PricePiasters { get; set; }
    public decimal MinQty { get; set; } = 1m;
}

public class StockLevel : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }
    public decimal Quantity { get; set; }
    public decimal ReservedQuantity { get; set; }
    public long AvgCostPiasters { get; set; }
}

public class ItemBatch : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public Item? Item { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public DateOnly? ExpiryDate { get; set; }
    public decimal Quantity { get; set; }
    public long CostPiasters { get; set; }
}

public class StockMovement : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public StockMovementType Type { get; set; }
    public decimal QuantityDelta { get; set; }
    public decimal QuantityBefore { get; set; }
    public decimal QuantityAfter { get; set; }
    public long UnitCostPiasters { get; set; }
    public string ReferenceType { get; set; } = string.Empty;
    public Guid? ReferenceId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string UserId { get; set; } = "cashier-1";
}

public class Shift : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public string UserId { get; set; } = "cashier-1";
    public int ShiftNumber { get; set; } = 1;
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    public long OpeningCashPiasters { get; set; }
    public long ExpectedCashPiasters { get; set; }
    public long? CountedCashPiasters { get; set; }
    public long? DifferencePiasters { get; set; }
    public ShiftStatus Status { get; set; } = ShiftStatus.Open;
    public string? Notes { get; set; }
}

public class Sale : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid ShiftId { get; set; }
    public Guid DeviceId { get; set; }
    public string UserId { get; set; } = "cashier-1";
    public string InvoiceNumber { get; set; } = string.Empty;
    public Guid PriceListId { get; set; }
    public string PriceListName { get; set; } = "قطاعي";
    public string? CustomerPhone { get; set; }
    public long SubTotalPiasters { get; set; }
    public long DiscountTotalPiasters { get; set; }
    public long TaxTotalPiasters { get; set; }
    public long TotalPiasters { get; set; }
    public long PaidTotalPiasters { get; set; }
    public long ChangeDuePiasters { get; set; }
    public SaleStatus Status { get; set; } = SaleStatus.Completed;
    public Guid IdempotencyKey { get; set; }
    public DateTimeOffset ClientCreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool HasPriceMismatch { get; set; }
    public string? VoidReason { get; set; }
    public string WhatsAppStatus { get; set; } = "none";

    public List<SaleLine> Lines { get; set; } = new();
    public List<SalePayment> Payments { get; set; } = new();
}

public class SaleLine : BaseEntity
{
    public Guid SaleId { get; set; }
    public Sale? Sale { get; set; }
    public Guid ItemId { get; set; }
    public string ItemNameAr { get; set; } = string.Empty;
    public string UnitName { get; set; } = "قطعة";
    public decimal UnitFactor { get; set; } = 1m;
    public string? Barcode { get; set; }
    public Guid? BatchId { get; set; }
    public decimal Quantity { get; set; }
    public long UnitPricePiasters { get; set; }
    public long DiscountPiasters { get; set; }
    public long LineTotalPiasters { get; set; }
    public long TaxPiasters { get; set; }
    public decimal TaxRatePercent { get; set; }
    public bool IsWeighed { get; set; }
}

public class SalePayment : BaseEntity
{
    public Guid SaleId { get; set; }
    public Sale? Sale { get; set; }
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    public long AmountPiasters { get; set; }
    public string? Reference { get; set; }
}

public class HeldSale : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public string TempNumber { get; set; } = string.Empty;
    public int ItemCount { get; set; }
    public long TotalPiasters { get; set; }
    public string PayloadJson { get; set; } = "{}";
}

public class AuditLog : BaseEntity
{
    public string UserId { get; set; } = "cashier-1";
    public Guid? DeviceId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Entity { get; set; } = string.Empty;
    public Guid? EntityId { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}
