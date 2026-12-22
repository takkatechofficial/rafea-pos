using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Dtos;

namespace Rafea.Infrastructure.Services;

public sealed class ReturnAndInventoryService : IReturnService, IInventoryService, IPurchasingService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly IAuthService _auth;

    public ReturnAndInventoryService(RafeaDbContext db, ITenantContext tenant, IAuthService auth)
    {
        _db = db;
        _tenant = tenant;
        _auth = auth;
    }

    // ==================== RETURNS (Screen 9) ====================
    public async Task<AppResult<SaleReturnDto>> CreateReturnAsync(CreateReturnRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Reason))
            return AppResult<SaleReturnDto>.Fail("RETURN_REASON_REQUIRED", "سبب المرتجع إجباري", 400);
        if (req.Lines is null || req.Lines.Count == 0)
            return AppResult<SaleReturnDto>.Fail("RETURN_LINES_EMPTY", "اختر صنف واحد على الأقل للإرجاع", 400);

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

        var sale = await _db.Sales
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == req.SaleId, ct);

        if (sale is null)
            return AppResult<SaleReturnDto>.Fail("SALE_NOT_FOUND", "الفاتورة غير موجودة", 404);
        if (sale.Status == SaleStatus.Voided)
            return AppResult<SaleReturnDto>.Fail("SALE_VOIDED", "الفاتورة ملغاة ولا يمكن إرجاعها", 409);

        if ((DateTimeOffset.UtcNow - sale.CreatedAt).TotalDays > 30 &&
            !_auth.ValidateElevatedToken(req.ElevatedToken, "returns.create"))
        {
            return AppResult<SaleReturnDto>.Fail("RETURN_EXPIRED", "الفاتورة أقدم من 30 يومًا — يلزم رقم المدير", 403);
        }

        var saleLineIds = sale.Lines.Select(sl => sl.Id).ToList();
        var prevReturned = (await _db.SaleReturnLines
            .Where(l => saleLineIds.Contains(l.SaleLineId))
            .ToListAsync(ct))
            .GroupBy(l => l.SaleLineId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var shift = await _db.Shifts.FirstOrDefaultAsync(s => s.DeviceId == _tenant.DeviceId && s.Status == ShiftStatus.Open, ct);
        Enum.TryParse<PaymentMethod>(req.RefundMethod, true, out var refundMethod);

        var ret = new SaleReturn
        {
            SaleId = sale.Id,
            BranchId = sale.BranchId,
            ShiftId = shift?.Id ?? sale.ShiftId,
            UserId = _tenant.UserId,
            Reason = req.Reason.Trim(),
            Notes = req.Notes,
            RefundMethod = refundMethod
        };

        long total = 0;
        foreach (var rl in req.Lines)
        {
            if (rl.Quantity <= 0) continue;
            var saleLine = sale.Lines.FirstOrDefault(l => l.Id == rl.SaleLineId);
            if (saleLine is null)
                return AppResult<SaleReturnDto>.Fail("SALE_LINE_NOT_FOUND", "سطر الفاتورة غير موجود", 404);

            var alreadyReturned = prevReturned.GetValueOrDefault(saleLine.Id);
            if (alreadyReturned + rl.Quantity > saleLine.Quantity)
            {
                return AppResult<SaleReturnDto>.Fail(
                    "RETURN_QTY_EXCEEDED",
                    $"كمية الإرجاع تتجاوز الكمية المباعة للصنف: {saleLine.ItemNameAr}",
                    400);
            }

            var lineTotal = (long)Math.Round(rl.Quantity * saleLine.UnitPricePiasters, MidpointRounding.AwayFromZero);
            total += lineTotal;

            ret.Lines.Add(new SaleReturnLine
            {
                ReturnId = ret.Id,
                SaleLineId = saleLine.Id,
                ItemId = saleLine.ItemId,
                ItemNameAr = saleLine.ItemNameAr,
                Quantity = rl.Quantity,
                UnitPricePiasters = saleLine.UnitPricePiasters,
                LineTotalPiasters = lineTotal,
                RestockBatchId = saleLine.BatchId
            });

            // Restore stock via StockMovements
            var restoreQty = rl.Quantity * saleLine.UnitFactor;
            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == sale.BranchId && s.ItemId == saleLine.ItemId, ct);
            if (stock is not null)
            {
                var before = stock.Quantity;
                stock.Quantity += restoreQty;
                _db.StockMovements.Add(new StockMovement
                {
                    BranchId = sale.BranchId,
                    ItemId = saleLine.ItemId,
                    Type = StockMovementType.SaleReturn,
                    QuantityDelta = restoreQty,
                    QuantityBefore = before,
                    QuantityAfter = stock.Quantity,
                    ReferenceType = "SaleReturn",
                    ReferenceId = ret.Id,
                    Note = $"مرتجع فاتورة {sale.InvoiceNumber}: {ret.Reason}",
                    UserId = _tenant.UserId
                });
            }
        }

        ret.TotalPiasters = total;
        if (refundMethod == PaymentMethod.Cash && shift is not null)
            shift.ExpectedCashPiasters = Math.Max(0, shift.ExpectedCashPiasters - total);

        _db.SaleReturns.Add(ret);
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            DeviceId = _tenant.DeviceId,
            Action = "returns.create",
            Entity = nameof(SaleReturn),
            EntityId = ret.Id,
            AfterJson = JsonSerializer.Serialize(new { sale.InvoiceNumber, ret.TotalPiasters, ret.Reason })
        });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return AppResult<SaleReturnDto>.Ok(MapReturn(ret));
    }

    public async Task<List<SaleReturnDto>> GetReturnsBySaleAsync(Guid saleId, CancellationToken ct = default)
    {
        var list = (await _db.SaleReturns
            .AsNoTracking()
            .Include(r => r.Lines)
            .Where(r => r.SaleId == saleId)
            .ToListAsync(ct))
            .OrderByDescending(r => r.CreatedAt)
            .ToList();
        return list.Select(MapReturn).ToList();
    }

    private static SaleReturnDto MapReturn(SaleReturn r) => new(
        r.Id, r.SaleId, r.Reason, r.TotalPiasters, r.RefundMethod.ToString(), r.CreatedAt,
        r.Lines.Select(l => new SaleReturnLineDto(l.ItemId, l.ItemNameAr, l.Quantity, l.UnitPricePiasters, l.LineTotalPiasters)).ToList());

    // ==================== INVENTORY & FEFO ====================
    public async Task<List<StockLevelDto>> GetStockLevelsAsync(string? filter = null, CancellationToken ct = default)
    {
        // Load active catalog items first, then left-join the selected branch stock
        // in memory. Older items may not have a StockLevel row yet; they must still
        // appear as zero so a manager can initialize their balance from this page.
        var items = await _db.Items
            .AsNoTracking()
            .Include(i => i.Prices)
            .Where(i => i.IsActive)
            .OrderBy(i => i.NameAr)
            .ToListAsync(ct);

        var itemIds = items.Select(i => i.Id).ToList();
        var stockByItem = await _db.StockLevels
            .AsNoTracking()
            .Where(s => s.BranchId == _tenant.BranchId && itemIds.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, ct);

        var retailId = Domain.Common.RafeaConstants.RetailPriceListId;
        var mapped = items.Select(item =>
        {
            stockByItem.TryGetValue(item.Id, out var stock);
            var quantity = stock?.Quantity ?? 0m;
            var reserved = stock?.ReservedQuantity ?? 0m;
            var avgCost = stock?.AvgCostPiasters ?? item.LastCostPiasters;
            var retail = item.Prices.FirstOrDefault(p => p.PriceListId == retailId)?.PricePiasters ?? 0;

            return new StockLevelDto(
                item.Id,
                item.NameAr,
                item.BaseUnit,
                quantity,
                reserved,
                item.ReorderLevel,
                (long)Math.Round(quantity * avgCost, MidpointRounding.AwayFromZero),
                (long)Math.Round(quantity * retail, MidpointRounding.AwayFromZero),
                quantity <= item.ReorderLevel,
                item.IsWeighed);
        }).ToList();

        if (string.Equals(filter, "low", StringComparison.OrdinalIgnoreCase))
            mapped = mapped.Where(x => x.IsLowStock).ToList();

        return mapped.OrderBy(x => x.Quantity).ThenBy(x => x.ItemNameAr).ToList();
    }

    public async Task<List<StockMovementDto>> GetMovementsAsync(Guid? itemId = null, int take = 100, CancellationToken ct = default)
    {
        var q = _db.StockMovements.AsNoTracking().Where(m => m.BranchId == _tenant.BranchId);
        if (itemId.HasValue) q = q.Where(m => m.ItemId == itemId.Value);

        var items = await _db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.NameAr, ct);
        var list = (await q.ToListAsync(ct))
            .OrderByDescending(m => m.At)
            .Take(take)
            .ToList();

        return list.Select(m => new StockMovementDto(
            m.Id, m.ItemId, items.GetValueOrDefault(m.ItemId, "صنف"),
            m.Type.ToString(), m.QuantityDelta, m.QuantityBefore, m.QuantityAfter,
            m.ReferenceType, m.Note, m.UserId, m.At)).ToList();
    }

    public async Task<List<ItemBatchDto>> GetBatchesAsync(bool expiringOnly = false, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var batches = await _db.ItemBatches
            .AsNoTracking()
            .Include(b => b.Item)
            .Where(b => b.BranchId == _tenant.BranchId && b.Quantity > 0)
            .OrderBy(b => b.ExpiryDate)
            .ToListAsync(ct);

        var mapped = batches.Select(b => new ItemBatchDto(
            b.Id, b.ItemId, b.Item?.NameAr ?? "صنف", b.BatchNumber,
            b.ExpiryDate, b.Quantity, b.CostPiasters,
            b.ExpiryDate.HasValue ? b.ExpiryDate.Value.DayNumber - today.DayNumber : null)).ToList();

        if (expiringOnly)
            mapped = mapped.Where(b => b.DaysToExpiry is <= 30).ToList();

        return mapped;
    }

    public async Task<AppResult<bool>> AdjustStockAsync(AdjustStockRequest req, CancellationToken ct = default)
    {
        if (req.ItemId == Guid.Empty)
            return AppResult<bool>.Fail("STOCK_ITEM_REQUIRED", "اختَر الصنف أولًا", 400);
        if (req.Delta <= 0 || req.Delta > 1_000_000m)
            return AppResult<bool>.Fail("STOCK_DELTA_INVALID", "كمية الإضافة لازم تكون أكبر من صفر وأقل من مليون", 400);
        if (string.IsNullOrWhiteSpace(req.Reason))
            return AppResult<bool>.Fail("STOCK_REASON_REQUIRED", "سبب إضافة المخزون مطلوب", 400);

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

        var item = await _db.Items.FirstOrDefaultAsync(i => i.Id == req.ItemId && i.IsActive, ct);
        if (item is null)
            return AppResult<bool>.Fail("ITEM_NOT_FOUND", "الصنف غير موجود أو غير نشط في هذا المحل", 404);

        var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == _tenant.BranchId && s.ItemId == req.ItemId, ct);
        if (stock is null)
        {
            // Backfill a missing branch balance instead of forcing the manager to
            // recreate the item. SaveChanges assigns TenantId through the DbContext.
            stock = new StockLevel
            {
                BranchId = _tenant.BranchId,
                ItemId = req.ItemId,
                Quantity = 0m,
                ReservedQuantity = 0m,
                AvgCostPiasters = item.LastCostPiasters
            };
            _db.StockLevels.Add(stock);
        }

        var before = stock.Quantity;
        stock.Quantity += req.Delta;
        _db.StockMovements.Add(new StockMovement
        {
            BranchId = _tenant.BranchId,
            ItemId = req.ItemId,
            Type = StockMovementType.Adjustment,
            QuantityDelta = req.Delta,
            QuantityBefore = before,
            QuantityAfter = stock.Quantity,
            UnitCostPiasters = stock.AvgCostPiasters,
            ReferenceType = "Restock",
            Note = $"{req.Reason.Trim()}: {req.Note?.Trim()}".Trim(),
            UserId = _tenant.UserId
        });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return AppResult<bool>.Ok(true);
    }

    public async Task<AppResult<bool>> RecordWastageAsync(CreateWastageRequest req, CancellationToken ct = default)
    {
        if (req.Quantity <= 0 || string.IsNullOrWhiteSpace(req.Reason))
            return AppResult<bool>.Fail("WASTAGE_INVALID", "الكمية والسبب إجباريان لتسجيل التالف", 400);

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

        var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == _tenant.BranchId && s.ItemId == req.ItemId, ct);
        if (stock is null)
            return AppResult<bool>.Fail("STOCK_NOT_FOUND", "رصيد الصنف غير موجود", 404);
        if (req.Quantity > stock.Quantity)
            return AppResult<bool>.Fail("WASTAGE_EXCEEDS_STOCK", $"كمية التالف ({req.Quantity}) أكبر من الرصيد الحالي ({stock.Quantity})", 409);

        var before = stock.Quantity;
        stock.Quantity -= req.Quantity;
        var costVal = (long)Math.Round(req.Quantity * stock.AvgCostPiasters, MidpointRounding.AwayFromZero);

        var w = new Wastage
        {
            BranchId = _tenant.BranchId,
            ItemId = req.ItemId,
            Quantity = req.Quantity,
            CostValuePiasters = costVal,
            Reason = req.Reason,
            Note = req.Note,
            UserId = _tenant.UserId
        };
        _db.Wastages.Add(w);
        _db.StockMovements.Add(new StockMovement
        {
            BranchId = _tenant.BranchId,
            ItemId = req.ItemId,
            Type = StockMovementType.Wastage,
            QuantityDelta = -req.Quantity,
            QuantityBefore = before,
            QuantityAfter = stock.Quantity,
            UnitCostPiasters = stock.AvgCostPiasters,
            ReferenceType = "Wastage",
            ReferenceId = w.Id,
            Note = $"{req.Reason}: {req.Note}",
            UserId = _tenant.UserId
        });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return AppResult<bool>.Ok(true);
    }

    public async Task<List<StockCountDto>> GetStockCountsAsync(CancellationToken ct = default)
    {
        var counts = (await _db.StockCounts
            .AsNoTracking()
            .Include(c => c.Lines)
            .Where(c => c.BranchId == _tenant.BranchId)
            .ToListAsync(ct))
            .OrderByDescending(c => c.CreatedAt)
            .ToList();

        return counts.Select(c => new StockCountDto(
            c.Id, c.Name, c.Status.ToString(), c.Blind, c.CreatedAt,
            c.Lines.Select(l => new StockCountLineDto(l.ItemId, l.ItemNameAr, l.SystemQty, l.CountedQty, l.DiffQty, l.DiffValuePiasters)).ToList())).ToList();
    }

    public async Task<AppResult<StockCountDto>> CreateStockCountAsync(CreateStockCountRequest req, CancellationToken ct = default)
    {
        var count = new StockCount
        {
            BranchId = _tenant.BranchId,
            Name = string.IsNullOrWhiteSpace(req.Name) ? $"جرد {DateTime.Now:dd/MM}" : req.Name.Trim(),
            Blind = req.Blind,
            Status = StockCountStatus.Counting
        };
        _db.StockCounts.Add(count);
        await _db.SaveChangesAsync(ct);
        return AppResult<StockCountDto>.Ok(new StockCountDto(count.Id, count.Name, count.Status.ToString(), count.Blind, count.CreatedAt, new()));
    }

    public async Task<AppResult<StockCountDto>> SubmitCountLinesAsync(Guid countId, List<StockCountLineInput> lines, CancellationToken ct = default)
    {
        var count = await _db.StockCounts.Include(c => c.Lines).FirstOrDefaultAsync(c => c.Id == countId, ct);
        if (count is null)
            return AppResult<StockCountDto>.Fail("COUNT_NOT_FOUND", "جلسة الجرد غير موجودة", 404);
        if (count.Status == StockCountStatus.Approved)
            return AppResult<StockCountDto>.Fail("COUNT_ALREADY_APPROVED", "تم اعتماد الجرد بالفعل", 409);

        var stockMap = await _db.StockLevels
            .Include(s => s.Item)
            .Where(s => s.BranchId == count.BranchId)
            .ToDictionaryAsync(s => s.ItemId, ct);

        _db.StockCountLines.RemoveRange(count.Lines);
        count.Lines.Clear();
        foreach (var l in lines)
        {
            if (!stockMap.TryGetValue(l.ItemId, out var stock)) continue;
            var diff = l.CountedQty - stock.Quantity;
            var diffVal = (long)Math.Round(diff * stock.AvgCostPiasters, MidpointRounding.AwayFromZero);
            var newLine = new StockCountLine
            {
                StockCountId = count.Id,
                ItemId = l.ItemId,
                ItemNameAr = stock.Item?.NameAr ?? "صنف",
                SystemQty = stock.Quantity,
                CountedQty = l.CountedQty,
                DiffQty = diff,
                DiffValuePiasters = diffVal
            };
            _db.StockCountLines.Add(newLine);
        }
        count.Status = StockCountStatus.Review;
        await _db.SaveChangesAsync(ct);

        return AppResult<StockCountDto>.Ok(new StockCountDto(
            count.Id, count.Name, count.Status.ToString(), count.Blind, count.CreatedAt,
            count.Lines.Select(l => new StockCountLineDto(l.ItemId, l.ItemNameAr, l.SystemQty, l.CountedQty, l.DiffQty, l.DiffValuePiasters)).ToList()));
    }

    public async Task<AppResult<StockCountDto>> ApproveStockCountAsync(Guid countId, CancellationToken ct = default)
    {
        var count = await _db.StockCounts.Include(c => c.Lines).FirstOrDefaultAsync(c => c.Id == countId, ct);
        if (count is null)
            return AppResult<StockCountDto>.Fail("COUNT_NOT_FOUND", "جلسة الجرد غير موجودة", 404);
        if (count.Status == StockCountStatus.Approved)
            return AppResult<StockCountDto>.Fail("COUNT_ALREADY_APPROVED", "تم اعتماد الجرد بالفعل", 409);

        foreach (var line in count.Lines.Where(l => l.DiffQty != 0))
        {
            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == count.BranchId && s.ItemId == line.ItemId, ct);
            if (stock is null) continue;
            var before = stock.Quantity;
            stock.Quantity = line.CountedQty;
            _db.StockMovements.Add(new StockMovement
            {
                BranchId = count.BranchId,
                ItemId = line.ItemId,
                Type = StockMovementType.Adjustment,
                QuantityDelta = line.DiffQty,
                QuantityBefore = before,
                QuantityAfter = stock.Quantity,
                UnitCostPiasters = stock.AvgCostPiasters,
                ReferenceType = "StockCount",
                ReferenceId = count.Id,
                Note = $"اعتماد جرد: {count.Name}",
                UserId = _tenant.UserId
            });
        }

        count.Status = StockCountStatus.Approved;
        count.ApprovedAt = DateTimeOffset.UtcNow;
        count.ApprovedBy = _tenant.UserId;
        await _db.SaveChangesAsync(ct);

        return AppResult<StockCountDto>.Ok(new StockCountDto(
            count.Id, count.Name, count.Status.ToString(), count.Blind, count.CreatedAt,
            count.Lines.Select(l => new StockCountLineDto(l.ItemId, l.ItemNameAr, l.SystemQty, l.CountedQty, l.DiffQty, l.DiffValuePiasters)).ToList()));
    }

    // ==================== PURCHASING & SUPPLIERS ====================
    public async Task<List<SupplierDto>> GetSuppliersAsync(CancellationToken ct = default)
    {
        var list = await _db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
        return list.Select(s => new SupplierDto(s.Id, s.Name, s.Phone, s.WhatsApp, s.Address, s.PaymentTermsDays, s.BalancePiasters)).ToList();
    }

    public async Task<AppResult<SupplierDto>> CreateSupplierAsync(CreateSupplierRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Phone))
            return AppResult<SupplierDto>.Fail("SUPPLIER_INVALID", "اسم المورد ورقم الموبايل إجباريان", 400);

        var sup = new Supplier
        {
            Name = req.Name.Trim(),
            Phone = req.Phone.Trim(),
            WhatsApp = req.WhatsApp ?? req.Phone.Trim(),
            Address = req.Address,
            PaymentTermsDays = req.PaymentTermsDays
        };
        _db.Suppliers.Add(sup);
        await _db.SaveChangesAsync(ct);
        return AppResult<SupplierDto>.Ok(new SupplierDto(sup.Id, sup.Name, sup.Phone, sup.WhatsApp, sup.Address, sup.PaymentTermsDays, sup.BalancePiasters));
    }

    public async Task<List<PurchaseOrderDto>> GetPurchaseOrdersAsync(CancellationToken ct = default)
    {
        var pos = (await _db.PurchaseOrders
            .AsNoTracking()
            .Include(p => p.Supplier)
            .Include(p => p.Lines)
            .ToListAsync(ct))
            .OrderByDescending(p => p.CreatedAt)
            .ToList();

        return pos.Select(p => new PurchaseOrderDto(
            p.Id, p.SupplierId, p.Supplier?.Name ?? "مورد", p.Number, p.Status.ToString(),
            p.TotalPiasters, p.CreatedAt,
            p.Lines.Select(l => new PurchaseOrderLineDto(l.ItemId, l.ItemNameAr, l.Qty, l.UnitCostPiasters, l.ReceivedQty)).ToList())).ToList();
    }

    public async Task<AppResult<PurchaseOrderDto>> CreatePurchaseOrderAsync(CreatePurchaseOrderRequest req, CancellationToken ct = default)
    {
        var sup = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == req.SupplierId, ct);
        if (sup is null) return AppResult<PurchaseOrderDto>.Fail("SUPPLIER_NOT_FOUND", "المورد غير موجود", 404);
        if (req.Lines.Count == 0) return AppResult<PurchaseOrderDto>.Fail("PO_EMPTY", "أضف صنف واحد على الأقل", 400);

        var itemMap = await _db.Items.Where(i => req.Lines.Select(l => l.ItemId).Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var count = await _db.PurchaseOrders.CountAsync(ct) + 1;

        var po = new PurchaseOrder
        {
            SupplierId = sup.Id,
            BranchId = _tenant.BranchId,
            Number = $"PO-{count:D4}",
            Status = PurchaseOrderStatus.Sent,
            Notes = req.Notes
        };

        long total = 0;
        foreach (var l in req.Lines)
        {
            if (!itemMap.TryGetValue(l.ItemId, out var item)) continue;
            total += (long)Math.Round(l.Qty * l.UnitCostPiasters, MidpointRounding.AwayFromZero);
            po.Lines.Add(new PurchaseOrderLine
            {
                PurchaseOrderId = po.Id,
                ItemId = l.ItemId,
                ItemNameAr = item.NameAr,
                Qty = l.Qty,
                UnitCostPiasters = l.UnitCostPiasters
            });
        }
        po.TotalPiasters = total;
        _db.PurchaseOrders.Add(po);
        await _db.SaveChangesAsync(ct);

        return AppResult<PurchaseOrderDto>.Ok(new PurchaseOrderDto(
            po.Id, sup.Id, sup.Name, po.Number, po.Status.ToString(), po.TotalPiasters, po.CreatedAt,
            po.Lines.Select(l => new PurchaseOrderLineDto(l.ItemId, l.ItemNameAr, l.Qty, l.UnitCostPiasters, l.ReceivedQty)).ToList()));
    }

    public async Task<AppResult<GoodsReceiptDto>> ReceiveGoodsAsync(CreateGoodsReceiptRequest req, CancellationToken ct = default)
    {
        if (req.Lines.Count == 0)
            return AppResult<GoodsReceiptDto>.Fail("RECEIPT_EMPTY", "لا توجد أصناف للاستلام", 400);

        var count = await _db.GoodsReceipts.CountAsync(ct) + 1;
        var gr = new GoodsReceipt
        {
            PurchaseOrderId = req.PurchaseOrderId,
            SupplierId = req.SupplierId,
            BranchId = _tenant.BranchId,
            Number = $"GR-{count:D4}",
            UserId = _tenant.UserId
        };

        foreach (var l in req.Lines)
        {
            if (l.Qty <= 0) continue;
            var batchNo = string.IsNullOrWhiteSpace(l.BatchNumber) ? $"B-{DateTime.UtcNow:yyMMdd}-{Random.Shared.Next(100, 999)}" : l.BatchNumber.Trim();
            gr.Lines.Add(new GoodsReceiptLine
            {
                ReceiptId = gr.Id,
                ItemId = l.ItemId,
                Qty = l.Qty,
                UnitCostPiasters = l.UnitCostPiasters,
                BatchNumber = batchNo,
                ExpiryDate = l.ExpiryDate
            });

            var item = await _db.Items.FirstOrDefaultAsync(i => i.Id == l.ItemId, ct);
            if (item is not null && l.UnitCostPiasters > 0)
                item.LastCostPiasters = l.UnitCostPiasters;

            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == _tenant.BranchId && s.ItemId == l.ItemId, ct);
            if (stock is null)
            {
                stock = new StockLevel { BranchId = _tenant.BranchId, ItemId = l.ItemId, Quantity = 0, AvgCostPiasters = l.UnitCostPiasters };
                _db.StockLevels.Add(stock);
            }

            var before = stock.Quantity;
            stock.Quantity += l.Qty;
            stock.AvgCostPiasters = l.UnitCostPiasters > 0 ? l.UnitCostPiasters : stock.AvgCostPiasters;

            _db.StockMovements.Add(new StockMovement
            {
                BranchId = _tenant.BranchId,
                ItemId = l.ItemId,
                Type = StockMovementType.Purchase,
                QuantityDelta = l.Qty,
                QuantityBefore = before,
                QuantityAfter = stock.Quantity,
                UnitCostPiasters = l.UnitCostPiasters,
                ReferenceType = "GoodsReceipt",
                ReferenceId = gr.Id,
                Note = $"استلام بضاعة {gr.Number}",
                UserId = _tenant.UserId
            });

            _db.ItemBatches.Add(new ItemBatch
            {
                BranchId = _tenant.BranchId,
                ItemId = l.ItemId,
                BatchNumber = batchNo,
                ExpiryDate = l.ExpiryDate,
                Quantity = l.Qty,
                CostPiasters = l.UnitCostPiasters
            });
        }

        if (req.PurchaseOrderId.HasValue)
        {
            var po = await _db.PurchaseOrders.Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == req.PurchaseOrderId.Value, ct);
            if (po is not null)
            {
                foreach (var gl in req.Lines)
                {
                    var pl = po.Lines.FirstOrDefault(x => x.ItemId == gl.ItemId);
                    if (pl is not null) pl.ReceivedQty += gl.Qty;
                }
                po.Status = po.Lines.All(x => x.ReceivedQty >= x.Qty) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.Partial;
            }
        }

        _db.GoodsReceipts.Add(gr);
        await _db.SaveChangesAsync(ct);
        return AppResult<GoodsReceiptDto>.Ok(new GoodsReceiptDto(gr.Id, gr.Number, gr.SupplierId, gr.ReceivedAt, gr.Lines.Count));
    }
}
