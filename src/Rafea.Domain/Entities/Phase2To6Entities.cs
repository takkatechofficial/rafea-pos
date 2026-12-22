using Rafea.Domain.Common;
using Rafea.Domain.Enums;

namespace Rafea.Domain.Entities;

// --- Returns (Screen 9 / Section 8) ---
public class SaleReturn : BaseEntity
{
    public Guid SaleId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ShiftId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public long TotalPiasters { get; set; }
    public PaymentMethod RefundMethod { get; set; } = PaymentMethod.Cash;
    public List<SaleReturnLine> Lines { get; set; } = new();
}

public class SaleReturnLine : BaseEntity
{
    public Guid ReturnId { get; set; }
    public SaleReturn? SaleReturn { get; set; }
    public Guid SaleLineId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemNameAr { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public long UnitPricePiasters { get; set; }
    public long LineTotalPiasters { get; set; }
    public Guid? RestockBatchId { get; set; }
}

// --- Stock Counts & Wastage (Phase 2) ---
public enum StockCountStatus
{
    Draft = 0,
    Counting = 1,
    Review = 2,
    Approved = 3,
    Cancelled = 4
}

public class StockCount : BaseEntity
{
    public Guid BranchId { get; set; }
    public string Name { get; set; } = string.Empty;
    public StockCountStatus Status { get; set; } = StockCountStatus.Counting;
    public bool Blind { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public List<StockCountLine> Lines { get; set; } = new();
}

public class StockCountLine : BaseEntity
{
    public Guid StockCountId { get; set; }
    public StockCount? StockCount { get; set; }
    public Guid ItemId { get; set; }
    public string ItemNameAr { get; set; } = string.Empty;
    public decimal SystemQty { get; set; }
    public decimal CountedQty { get; set; }
    public decimal DiffQty { get; set; }
    public long DiffValuePiasters { get; set; }
}

public class Wastage : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public decimal Quantity { get; set; }
    public long CostValuePiasters { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? Note { get; set; }
    public string UserId { get; set; } = string.Empty;
}

// --- Purchasing & Suppliers (Phase 2) ---
public enum PurchaseOrderStatus
{
    Draft = 0,
    Sent = 1,
    Partial = 2,
    Received = 3,
    Cancelled = 4
}

public class Supplier : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? WhatsApp { get; set; }
    public string? Address { get; set; }
    public int PaymentTermsDays { get; set; }
    public long BalancePiasters { get; set; }
}

public class PurchaseOrder : BaseEntity
{
    public Guid SupplierId { get; set; }
    public Supplier? Supplier { get; set; }
    public Guid BranchId { get; set; }
    public string Number { get; set; } = string.Empty;
    public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;
    public DateTimeOffset? ExpectedAt { get; set; }
    public long TotalPiasters { get; set; }
    public string? Notes { get; set; }
    public List<PurchaseOrderLine> Lines { get; set; } = new();
}

public class PurchaseOrderLine : BaseEntity
{
    public Guid PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public Guid ItemId { get; set; }
    public string ItemNameAr { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public long UnitCostPiasters { get; set; }
    public decimal ReceivedQty { get; set; }
}

public class GoodsReceipt : BaseEntity
{
    public Guid? PurchaseOrderId { get; set; }
    public Guid SupplierId { get; set; }
    public Guid BranchId { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public string UserId { get; set; } = string.Empty;
    public List<GoodsReceiptLine> Lines { get; set; } = new();
}

public class GoodsReceiptLine : BaseEntity
{
    public Guid ReceiptId { get; set; }
    public GoodsReceipt? Receipt { get; set; }
    public Guid ItemId { get; set; }
    public decimal Qty { get; set; }
    public long UnitCostPiasters { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public DateOnly? ExpiryDate { get; set; }
}

// --- Customers, Loyalty & Credit (Phase 3) ---
public class Customer : BaseEntity
{
    public string Phone { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateOnly? BirthDate { get; set; }
    public string? Notes { get; set; }
    public Guid? PriceListId { get; set; }
    public long CreditLimitPiasters { get; set; } = 50000; // Default 500.00 EGP
    public long BalancePiasters { get; set; }
    public int Points { get; set; }
    public bool MarketingOptOut { get; set; }
}

public class CustomerLedger : BaseEntity
{
    public Guid CustomerId { get; set; }
    public string Type { get; set; } = "Sale"; // Sale | Payment | Adjustment
    public long AmountPiasters { get; set; }
    public long BalanceAfterPiasters { get; set; }
    public string? Reference { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public class LoyaltyTransaction : BaseEntity
{
    public Guid CustomerId { get; set; }
    public Guid? SaleId { get; set; }
    public int PointsDelta { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

// --- Promotions & Coupons (Phase 3) ---
public class Promotion : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "BxGy"; // Item | Category | Cart | BxGy
    public long Value { get; set; } // percent or piasters or free qty
    public string ValueKind { get; set; } = "Percent"; // Percent | Amount | Buy2Get1
    public Guid? TargetItemId { get; set; }
    public Guid? TargetCategoryId { get; set; }
    public long? MinCartPiasters { get; set; }
    public DateTimeOffset StartsAt { get; set; } = DateTimeOffset.UtcNow.AddDays(-1);
    public DateTimeOffset EndsAt { get; set; } = DateTimeOffset.UtcNow.AddMonths(3);
    public bool IsActive { get; set; } = true;
}

public class Coupon : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string DiscountKind { get; set; } = "Amount"; // Percent | Amount
    public long Value { get; set; }
    public int MaxUses { get; set; } = 100;
    public int UsedCount { get; set; }
    public DateTimeOffset StartsAt { get; set; } = DateTimeOffset.UtcNow.AddDays(-1);
    public DateTimeOffset EndsAt { get; set; } = DateTimeOffset.UtcNow.AddMonths(3);
    public bool IsActive { get; set; } = true;
}

// --- Online Store & Orders (Phase 4) ---
public enum OnlineOrderStatus
{
    Draft = 0,
    AwaitingTransfer = 1,
    Paid = 2,
    Ready = 3,
    OutForDelivery = 4,
    Delivered = 5,
    Cancelled = 6,
    Rejected = 7,
    PaymentUnderReview = 8,
    Confirmed = 9,
    Preparing = 10
}

public class DeliveryZone : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public long FeePiasters { get; set; }
    public long MinOrderPiasters { get; set; }
    public string EtaText { get; set; } = "خلال 60 دقيقة";
}

public class OnlineOrder : BaseEntity
{
    public Guid BranchId { get; set; }
    public string Code { get; set; } = string.Empty; // e.g. ر1452
    public string CustomerName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? Address { get; set; }
    public Guid? ZoneId { get; set; }
    public string Fulfilment { get; set; } = "Delivery"; // Pickup | Delivery
    public long SubTotalPiasters { get; set; }
    public long DeliveryFeePiasters { get; set; }
    public long TotalPiasters { get; set; }
    public OnlineOrderStatus Status { get; set; } = OnlineOrderStatus.AwaitingTransfer;
    public string TrackingToken { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public string? Notes { get; set; }
    public Guid? ConvertedSaleId { get; set; }
    public string? PaymentProofPath { get; set; }
    public string? PaymentProofMime { get; set; }
    public int? PaymentProofSize { get; set; }
    public DateTimeOffset? PaymentProofAt { get; set; }
    public string? TransferReference { get; set; }
    public string? DriverName { get; set; }
    public string? DriverPhone { get; set; }
    public List<OnlineOrderLine> Lines { get; set; } = new();
    public List<PaymentProof> PaymentProofs { get; set; } = new();
    public List<OrderStatusHistory> StatusHistory { get; set; } = new();
}

public class OrderStatusHistory : BaseEntity
{
    public Guid OrderId { get; set; }
    public OnlineOrder? Order { get; set; }
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = string.Empty;
    public string ChangedBy { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public class OnlineOrderLine : BaseEntity
{
    public Guid OrderId { get; set; }
    public OnlineOrder? Order { get; set; }
    public Guid ItemId { get; set; }
    public string ItemNameAr { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public long UnitPricePiasters { get; set; }
    public long LineTotalPiasters { get; set; }
}

public class PaymentProof : BaseEntity
{
    public Guid OrderId { get; set; }
    public OnlineOrder? Order { get; set; }
    public string FileUrl { get; set; } = string.Empty;
    public string FileHash { get; set; } = string.Empty;
    public string? TransactionRef { get; set; }
    public DateTimeOffset UploadedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? VerifiedBy { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? RejectionReason { get; set; }
}

// --- Settings & WhatsApp Queue (Phase 4 & 6) ---
public class StoreSetting : BaseEntity
{
    public string Key { get; set; } = string.Empty;
    public string ValueJson { get; set; } = "{}";
    public string ValueType { get; set; } = "string";
    public string GroupName { get; set; } = "store";
    public string LabelAr { get; set; } = string.Empty;
    public bool IsSecret { get; set; }
}

public class WhatsAppMessage : BaseEntity
{
    public string ToPhone { get; set; } = string.Empty;
    public string TemplateName { get; set; } = "invoice_utility";
    public string PayloadJson { get; set; } = "{}";
    public string Status { get; set; } = "Queued"; // Queued | Sent | Delivered | Failed
    public string? Error { get; set; }
    public Guid? SaleId { get; set; }
}
