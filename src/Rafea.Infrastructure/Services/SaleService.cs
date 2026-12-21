using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Common;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Dtos;
using Rafea.Shared.Money;

namespace Rafea.Infrastructure.Services;

public sealed class SaleService : ISaleService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;

    public SaleService(RafeaDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<AppResult<SaleResponseDto>> CreateSaleAsync(
        CreateSaleRequest req,
        Guid? headerIdempotencyKey = null,
        CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0)
            return AppResult<SaleResponseDto>.Fail("SALE_EMPTY", "الفاتورة فاضية — أضف صنف واحد على الأقل", 400);

        var idempotencyKey = headerIdempotencyKey ?? req.IdempotencyKey ?? Guid.NewGuid();
        var existingSale = await _db.Sales
            .AsNoTracking()
            .Include(s => s.Lines)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.IdempotencyKey == idempotencyKey, ct);

        if (existingSale is not null)
            return AppResult<SaleResponseDto>.Ok(MapSale(existingSale, wasDuplicate: true));

        var branchId = req.BranchId ?? _tenant.BranchId;
        var deviceId = req.DeviceId ?? _tenant.DeviceId;

        var shift = req.ShiftId.HasValue
            ? await _db.Shifts.FirstOrDefaultAsync(s => s.Id == req.ShiftId.Value && s.Status == ShiftStatus.Open, ct)
            : await _db.Shifts.FirstOrDefaultAsync(s => s.DeviceId == deviceId && s.Status == ShiftStatus.Open, ct);

        if (shift is null)
        {
            return AppResult<SaleResponseDto>.Fail("SHIFT_NOT_OPEN", "لا توجد وردية مفتوحة — افتح وردية أولًا", 409);
        }

        var priceList = await _db.PriceLists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == req.PriceListId, ct)
            ?? await _db.PriceLists.AsNoTracking().FirstOrDefaultAsync(p => p.IsDefault, ct);

        if (priceList is null)
            return AppResult<SaleResponseDto>.Fail("PRICE_LIST_NOT_FOUND", "قائمة الأسعار غير موجودة", 404);

        var itemIds = req.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await _db.Items
            .Include(i => i.TaxRate)
            .Include(i => i.Prices)
            .Where(i => itemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, ct);

        var priceLists = await _db.PriceLists.AsNoTracking().ToListAsync(ct);

        long subTotal = 0;
        long lineDiscounts = 0;
        long taxTotal = 0;
        bool hasPriceMismatch = false;

        var saleNumberCount = await _db.Sales.CountAsync(s => s.ShiftId == shift.Id, ct) + 1;
        var invoiceNumber = $"R-{shift.ShiftNumber:D2}-{saleNumberCount:D4}";

        var sale = new Sale
        {
            BranchId = branchId,
            ShiftId = shift.Id,
            DeviceId = deviceId,
            UserId = _tenant.UserId,
            InvoiceNumber = invoiceNumber,
            PriceListId = priceList.Id,
            PriceListName = priceList.Name,
            CustomerPhone = string.IsNullOrWhiteSpace(req.CustomerPhone) ? null : req.CustomerPhone.Trim(),
            Status = SaleStatus.Completed,
            IdempotencyKey = idempotencyKey,
            ClientCreatedAt = req.ClientCreatedAt ?? DateTimeOffset.UtcNow,
            WhatsAppStatus = string.IsNullOrWhiteSpace(req.CustomerPhone) ? "none" : "not_configured"
        };

        var stockMovements = new List<StockMovement>();

        foreach (var lr in req.Lines)
        {
            if (lr.Quantity <= 0)
                return AppResult<SaleResponseDto>.Fail("SALE_LINE_QTY_INVALID", "الكمية لازم تكون أكبر من صفر", 400);

            if (!items.TryGetValue(lr.ItemId, out var item))
                return AppResult<SaleResponseDto>.Fail("ITEM_NOT_FOUND", "أحد الأصناف غير موجود بالكتالوج", 404);

            var unitFactor = lr.UnitFactor > 0 ? lr.UnitFactor : 1m;
            var serverBasePrice = ResolvePriceForList(item, priceLists, priceList.Kind);
            var expectedUnitPrice = (long)Math.Round(serverBasePrice * unitFactor, MidpointRounding.AwayFromZero);

            // Server price is authoritative — reject client-supplied price tampering
            if (lr.UnitPricePiasters > 0 && lr.UnitPricePiasters != expectedUnitPrice)
            {
                hasPriceMismatch = true;
                return AppResult<SaleResponseDto>.Fail(
                    "PRICE_MISMATCH",
                    $"سعر الصنف «{item.NameAr}» تغيّر على السيرفر — أعد تحميل الفاتورة",
                    409);
            }
            var effectiveUnitPrice = expectedUnitPrice;

            var gross = (long)Math.Round(lr.Quantity * effectiveUnitPrice, MidpointRounding.AwayFromZero);
            var disc = Math.Clamp(lr.DiscountPiasters, 0, gross);
            var lineTotal = gross - disc;
            var taxRate = item.TaxRate?.Rate ?? 14m;
            var lineTax = MoneyHelper.ExtractVatInclusive(lineTotal, taxRate);

            subTotal += gross;
            lineDiscounts += disc;
            taxTotal += lineTax;

            sale.Lines.Add(new SaleLine
            {
                SaleId = sale.Id,
                ItemId = item.Id,
                ItemNameAr = item.NameAr,
                UnitName = string.IsNullOrWhiteSpace(lr.UnitName) ? item.BaseUnit : lr.UnitName.Trim(),
                UnitFactor = unitFactor,
                Barcode = lr.Barcode,
                Quantity = lr.Quantity,
                UnitPricePiasters = effectiveUnitPrice,
                DiscountPiasters = disc,
                LineTotalPiasters = lineTotal,
                TaxPiasters = lineTax,
                TaxRatePercent = taxRate,
                IsWeighed = lr.IsWeighed || item.IsWeighed
            });

            // Stock movement invariant (Section 8): NEVER edit StockLevels without StockMovements
            var stockDelta = -(lr.Quantity * unitFactor);
            var stockLevel = await _db.StockLevels
                .FirstOrDefaultAsync(s => s.BranchId == branchId && s.ItemId == item.Id, ct);

            if (stockLevel is null)
            {
                stockLevel = new StockLevel
                {
                    BranchId = branchId,
                    ItemId = item.Id,
                    Quantity = 0,
                    AvgCostPiasters = item.LastCostPiasters
                };
                _db.StockLevels.Add(stockLevel);
            }

            var beforeQty = stockLevel.Quantity;
            stockLevel.Quantity += stockDelta; // Negative allowed on POS per Section 7 offline rule

            stockMovements.Add(new StockMovement
            {
                BranchId = branchId,
                ItemId = item.Id,
                Type = StockMovementType.Sale,
                QuantityDelta = stockDelta,
                QuantityBefore = beforeQty,
                QuantityAfter = stockLevel.Quantity,
                UnitCostPiasters = item.LastCostPiasters,
                ReferenceType = "Sale",
                ReferenceId = sale.Id,
                Note = $"فاتورة {invoiceNumber}",
                UserId = _tenant.UserId
            });
        }

        var invoiceDiscount = Math.Clamp(req.InvoiceDiscountPiasters, 0, Math.Max(0, subTotal - lineDiscounts));
        var total = Math.Max(0, subTotal - lineDiscounts - invoiceDiscount);
        if (total <= 0)
            return AppResult<SaleResponseDto>.Fail("SALE_TOTAL_ZERO", "لا يمكن إتمام فاتورة بإجمالي صفر", 400);

        // Validate payments
        var payments = req.Payments ?? new List<SalePaymentRequest>();
        if (payments.Count == 0)
            return AppResult<SaleResponseDto>.Fail("PAYMENT_REQUIRED", "اختر طريقة الدفع وأدخل المبلغ", 400);

        long paidTotal = 0;
        long cashReceived = 0;
        foreach (var pr in payments)
        {
            if (pr.AmountPiasters <= 0) continue;
            if (!Enum.TryParse<PaymentMethod>(pr.Method, true, out var method))
                return AppResult<SaleResponseDto>.Fail("PAYMENT_METHOD_INVALID", "طريقة الدفع غير صالحة", 400);
            sale.Payments.Add(new SalePayment
            {
                SaleId = sale.Id,
                Method = method,
                AmountPiasters = pr.AmountPiasters,
                Reference = pr.Reference
            });
            paidTotal += pr.AmountPiasters;
            if (method == PaymentMethod.Cash)
                cashReceived += pr.AmountPiasters;
        }

        if (paidTotal < total)
        {
            var shortPiasters = total - paidTotal;
            return AppResult<SaleResponseDto>.Fail(
                "PAYMENT_INSUFFICIENT",
                $"المبلغ ناقص {MoneyHelper.FormatEgp(shortPiasters)}",
                400);
        }

        var changeDue = Math.Max(0, paidTotal - total);
        var netCashToDrawer = Math.Max(0, cashReceived - changeDue);

        sale.SubTotalPiasters = subTotal;
        sale.DiscountTotalPiasters = lineDiscounts + invoiceDiscount;
        sale.TaxTotalPiasters = taxTotal;
        sale.TotalPiasters = total;
        sale.PaidTotalPiasters = paidTotal;
        sale.ChangeDuePiasters = changeDue;
        sale.HasPriceMismatch = hasPriceMismatch;

        shift.ExpectedCashPiasters += netCashToDrawer;

        _db.Sales.Add(sale);
        _db.StockMovements.AddRange(stockMovements);
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            DeviceId = deviceId,
            Action = "sales.create",
            Entity = nameof(Sale),
            EntityId = sale.Id,
            AfterJson = JsonSerializer.Serialize(new { sale.InvoiceNumber, sale.TotalPiasters, sale.TaxTotalPiasters, sale.PriceListName, hasPriceMismatch })
        });

        await _db.SaveChangesAsync(ct);
        return AppResult<SaleResponseDto>.Ok(MapSale(sale, wasDuplicate: false));
    }

    public async Task<SaleResponseDto?> GetSaleByIdAsync(Guid id, CancellationToken ct = default)
    {
        var sale = await _db.Sales
            .AsNoTracking()
            .Include(s => s.Lines)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        return sale is null ? null : MapSale(sale, false);
    }

    public async Task<PagedResult<SaleResponseDto>> GetSalesAsync(
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.Sales
            .AsNoTracking()
            .Include(s => s.Lines)
            .Include(s => s.Payments)
            .AsQueryable();

        if (from.HasValue) query = query.Where(s => s.CreatedAt >= from.Value);
        if (to.HasValue) query = query.Where(s => s.CreatedAt <= to.Value);

        var total = await query.CountAsync(ct);
        var items = (await query.ToListAsync(ct))
            .OrderByDescending(s => s.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new PagedResult<SaleResponseDto>(items.Select(s => MapSale(s, false)).ToList(), page, pageSize, total);
    }

    public async Task<AppResult<SaleResponseDto>> VoidSaleAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var sale = await _db.Sales
            .Include(s => s.Lines)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (sale is null)
            return AppResult<SaleResponseDto>.Fail("SALE_NOT_FOUND", "الفاتورة غير موجودة", 404);
        if (sale.Status == SaleStatus.Voided)
            return AppResult<SaleResponseDto>.Fail("SALE_ALREADY_VOIDED", "الفاتورة ملغاة بالفعل", 409);

        sale.Status = SaleStatus.Voided;
        sale.VoidReason = string.IsNullOrWhiteSpace(reason) ? "إلغاء من الكاشير" : reason.Trim();

        // Reverse net cash contribution from the shift drawer if the shift is still present
        var cashPaid = sale.Payments.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.AmountPiasters);
        var netCashToReverse = Math.Max(0, cashPaid - sale.ChangeDuePiasters);
        if (netCashToReverse > 0)
        {
            var shift = await _db.Shifts.FirstOrDefaultAsync(s => s.Id == sale.ShiftId, ct);
            if (shift is not null)
                shift.ExpectedCashPiasters = Math.Max(0, shift.ExpectedCashPiasters - netCashToReverse);
        }

        foreach (var line in sale.Lines)
        {
            var restoreQty = line.Quantity * line.UnitFactor;
            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == sale.BranchId && s.ItemId == line.ItemId, ct);
            if (stock is not null)
            {
                var before = stock.Quantity;
                stock.Quantity += restoreQty;
                _db.StockMovements.Add(new StockMovement
                {
                    BranchId = sale.BranchId,
                    ItemId = line.ItemId,
                    Type = StockMovementType.SaleReturn,
                    QuantityDelta = restoreQty,
                    QuantityBefore = before,
                    QuantityAfter = stock.Quantity,
                    ReferenceType = "SaleVoid",
                    ReferenceId = sale.Id,
                    Note = $"إلغاء فاتورة {sale.InvoiceNumber}: {sale.VoidReason}",
                    UserId = _tenant.UserId
                });
            }
        }

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            DeviceId = _tenant.DeviceId,
            Action = "sales.void",
            Entity = nameof(Sale),
            EntityId = sale.Id,
            AfterJson = JsonSerializer.Serialize(new { sale.InvoiceNumber, sale.VoidReason })
        });

        await _db.SaveChangesAsync(ct);
        return AppResult<SaleResponseDto>.Ok(MapSale(sale, false));
    }

    public async Task<AppResult<SaleResponseDto>> SendWhatsAppAsync(Guid id, string customerPhone, CancellationToken ct = default)
    {
        var sale = await _db.Sales
            .Include(s => s.Lines)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (sale is null)
            return AppResult<SaleResponseDto>.Fail("SALE_NOT_FOUND", "الفاتورة غير موجودة", 404);

        // Honest WhatsApp check (v2 Section 2): return 422 WHATSAPP_NOT_CONFIGURED instead of 500
        var token = Environment.GetEnvironmentVariable("WHATSAPP_TOKEN");
        var phoneId = Environment.GetEnvironmentVariable("WHATSAPP_PHONE_NUMBER_ID");
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(phoneId))
        {
            sale.WhatsAppStatus = "not_configured";
            await _db.SaveChangesAsync(ct);
            return AppResult<SaleResponseDto>.Fail(
                "WHATSAPP_NOT_CONFIGURED",
                "الواتساب مش متظبط — الفاتورة اتحفظت لكن مش هتتبعت تلقائيًا",
                422);
        }

        var digits = new string((customerPhone ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 11 || !digits.StartsWith("01"))
            return AppResult<SaleResponseDto>.Fail("PHONE_INVALID", "رقم الموبايل لازم يبدأ بـ 01 ويكون 11 رقمًا", 400);

        sale.CustomerPhone = digits;
        sale.WhatsAppStatus = "queued";
        await _db.SaveChangesAsync(ct);
        return AppResult<SaleResponseDto>.Ok(MapSale(sale, false));
    }

    public async Task<SyncSalesResponseDto> SyncSalesAsync(SyncSalesRequest request, CancellationToken ct = default)
    {
        var accepted = new List<SaleResponseDto>();
        var rejected = new List<SyncRejectedSaleDto>();

        foreach (var saleReq in request.Sales.Take(500))
        {
            var res = await CreateSaleAsync(saleReq, saleReq.IdempotencyKey, ct);
            if (res.IsSuccess && res.Value is not null)
                accepted.Add(res.Value);
            else
                rejected.Add(new SyncRejectedSaleDto(saleReq.IdempotencyKey, res.Error?.Code ?? "SYNC_ERROR", res.Error?.TitleAr ?? "تعذر المزامنة"));
        }

        return new SyncSalesResponseDto(accepted, rejected);
    }

    public async Task<List<HeldSaleDto>> GetHeldSalesAsync(CancellationToken ct = default)
    {
        var held = (await _db.HeldSales
            .AsNoTracking()
            .Where(h => h.BranchId == _tenant.BranchId)
            .ToListAsync(ct))
            .OrderByDescending(h => h.CreatedAt)
            .ToList();

        return held.Select(h => new HeldSaleDto(
            h.Id, h.TempNumber, h.ItemCount, h.TotalPiasters, h.PayloadJson, h.CreatedAt)).ToList();
    }

    public async Task<AppResult<HeldSaleDto>> HoldSaleAsync(HoldSaleRequest req, CancellationToken ct = default)
    {
        var count = await _db.HeldSales.CountAsync(h => h.BranchId == _tenant.BranchId, ct);
        if (count >= 10)
            return AppResult<HeldSaleDto>.Fail("HELD_SALES_LIMIT", "الحد الأقصى 10 فواتير معلّقة", 409);

        var held = new HeldSale
        {
            BranchId = _tenant.BranchId,
            DeviceId = _tenant.DeviceId,
            TempNumber = string.IsNullOrWhiteSpace(req.TempNumber) ? $"معلّقة {count + 1}" : req.TempNumber.Trim(),
            ItemCount = req.ItemCount,
            TotalPiasters = req.TotalPiasters,
            PayloadJson = req.PayloadJson
        };
        _db.HeldSales.Add(held);
        await _db.SaveChangesAsync(ct);
        return AppResult<HeldSaleDto>.Ok(new HeldSaleDto(held.Id, held.TempNumber, held.ItemCount, held.TotalPiasters, held.PayloadJson, held.CreatedAt));
    }

    public async Task<AppResult<bool>> DeleteHeldSaleAsync(Guid id, CancellationToken ct = default)
    {
        var held = await _db.HeldSales.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (held is null) return AppResult<bool>.Ok(false);
        held.IsDeleted = true;
        await _db.SaveChangesAsync(ct);
        return AppResult<bool>.Ok(true);
    }

    private static long ResolvePriceForList(Item item, List<PriceList> lists, PriceListKind kind)
    {
        var retailId = lists.FirstOrDefault(p => p.Kind == PriceListKind.Retail)?.Id ?? RafeaConstants.RetailPriceListId;
        var halfId = lists.FirstOrDefault(p => p.Kind == PriceListKind.HalfWholesale)?.Id ?? RafeaConstants.HalfWholesalePriceListId;
        var wsId = lists.FirstOrDefault(p => p.Kind == PriceListKind.Wholesale)?.Id ?? RafeaConstants.WholesalePriceListId;

        var retail = item.Prices.FirstOrDefault(p => p.PriceListId == retailId)?.PricePiasters ?? 0;
        var explicitHalf = item.Prices.FirstOrDefault(p => p.PriceListId == halfId)?.PricePiasters;
        var ws = item.Prices.FirstOrDefault(p => p.PriceListId == wsId)?.PricePiasters ?? retail;

        return kind switch
        {
            PriceListKind.HalfWholesale => MoneyHelper.ResolveHalfWholesale(retail, explicitHalf, ws).PricePiasters,
            PriceListKind.Wholesale => ws,
            _ => retail
        };
    }

    private static SaleResponseDto MapSale(Sale s, bool wasDuplicate) => new(
        s.Id,
        s.InvoiceNumber,
        s.PriceListId,
        s.PriceListName,
        s.CustomerPhone,
        s.SubTotalPiasters,
        s.DiscountTotalPiasters,
        s.TaxTotalPiasters,
        s.TotalPiasters,
        s.PaidTotalPiasters,
        s.ChangeDuePiasters,
        s.Status.ToString(),
        s.HasPriceMismatch,
        wasDuplicate,
        s.WhatsAppStatus,
        s.CreatedAt,
        s.Lines.Select(l => new SaleLineResponseDto(
            l.Id, l.ItemId, l.ItemNameAr, l.UnitName, l.UnitFactor, l.Barcode,
            l.Quantity, l.UnitPricePiasters, l.DiscountPiasters, l.LineTotalPiasters,
            l.TaxPiasters, l.TaxRatePercent, l.IsWeighed)).ToList(),
        s.Payments.Select(p => new SalePaymentResponseDto(
            p.Method.ToString(), p.AmountPiasters, p.Reference)).ToList());
}
