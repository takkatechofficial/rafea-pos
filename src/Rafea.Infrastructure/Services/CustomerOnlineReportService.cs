using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Common;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Dtos;

namespace Rafea.Infrastructure.Services;

public sealed class CustomerOnlineReportService : ICustomerAndPromoService, IOnlineOrderService, IReportAndAdminService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly ICatalogService _catalog;
    private readonly IFloatService _float;

    public CustomerOnlineReportService(
        RafeaDbContext db,
        ITenantContext tenant,
        ICatalogService catalog,
        IFloatService floatSvc)
    {
        _db = db;
        _tenant = tenant;
        _catalog = catalog;
        _float = floatSvc;
    }

    // ==================== CUSTOMERS & PROMOTIONS ====================
    public async Task<List<CustomerDto>> GetCustomersAsync(string? search = null, CancellationToken ct = default)
    {
        var q = _db.Customers.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
            q = q.Where(c => c.Phone.Contains(search) || c.Name.Contains(search));

        var list = await q.OrderBy(c => c.Name).ToListAsync(ct);
        return list.Select(c => new CustomerDto(c.Id, c.Phone, c.Name, c.CreditLimitPiasters, c.BalancePiasters, c.Points, c.MarketingOptOut, c.PriceListId)).ToList();
    }

    public async Task<AppResult<CustomerDto>> CreateCustomerAsync(CreateCustomerRequest req, CancellationToken ct = default)
    {
        var digits = new string((req.Phone ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 11 || !digits.StartsWith("01") || string.IsNullOrWhiteSpace(req.Name))
            return AppResult<CustomerDto>.Fail("CUSTOMER_INVALID", "الاسم ورقم الموبايل (11 رقم يبدأ بـ 01) مطلوبان", 400);

        if (await _db.Customers.AnyAsync(c => c.Phone == digits, ct))
            return AppResult<CustomerDto>.Fail("CUSTOMER_DUPLICATE", "رقم الموبايل مسجل لعميل آخر", 409);

        var c = new Customer
        {
            Phone = digits,
            Name = req.Name.Trim(),
            CreditLimitPiasters = Math.Max(0, req.CreditLimitPiasters),
            PriceListId = req.PriceListId
        };
        _db.Customers.Add(c);
        await _db.SaveChangesAsync(ct);
        return AppResult<CustomerDto>.Ok(new CustomerDto(c.Id, c.Phone, c.Name, c.CreditLimitPiasters, c.BalancePiasters, c.Points, c.MarketingOptOut, c.PriceListId));
    }

    public async Task<AppResult<CustomerDto>> RecordCustomerPaymentAsync(Guid customerId, CustomerPaymentRequest req, CancellationToken ct = default)
    {
        var c = await _db.Customers.FirstOrDefaultAsync(x => x.Id == customerId, ct);
        if (c is null) return AppResult<CustomerDto>.Fail("CUSTOMER_NOT_FOUND", "العميل غير موجود", 404);
        if (req.AmountPiasters <= 0) return AppResult<CustomerDto>.Fail("AMOUNT_INVALID", "المبلغ لازم يكون أكبر من صفر", 400);

        c.BalancePiasters = Math.Max(0, c.BalancePiasters - req.AmountPiasters);
        _db.CustomerLedgers.Add(new CustomerLedger
        {
            CustomerId = c.Id,
            Type = "Payment",
            AmountPiasters = -req.AmountPiasters,
            BalanceAfterPiasters = c.BalancePiasters,
            Reference = req.Note ?? "سداد آجل"
        });
        await _db.SaveChangesAsync(ct);
        return AppResult<CustomerDto>.Ok(new CustomerDto(c.Id, c.Phone, c.Name, c.CreditLimitPiasters, c.BalancePiasters, c.Points, c.MarketingOptOut, c.PriceListId));
    }

    public async Task<AppResult<CustomerDto>> ToggleOptOutAsync(Guid customerId, bool optOut, CancellationToken ct = default)
    {
        var c = await _db.Customers.FirstOrDefaultAsync(x => x.Id == customerId, ct);
        if (c is null) return AppResult<CustomerDto>.Fail("CUSTOMER_NOT_FOUND", "العميل غير موجود", 404);
        c.MarketingOptOut = optOut;
        await _db.SaveChangesAsync(ct);
        return AppResult<CustomerDto>.Ok(new CustomerDto(c.Id, c.Phone, c.Name, c.CreditLimitPiasters, c.BalancePiasters, c.Points, c.MarketingOptOut, c.PriceListId));
    }

    public async Task<AppResult<PrivacyActionResultDto>> ProcessPublicPrivacyRequestAsync(PrivacyActionRequest req, CancellationToken ct = default)
    {
        var digits = new string((req.Phone ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 11 || !digits.StartsWith("01"))
            return AppResult<PrivacyActionResultDto>.Fail("PHONE_INVALID", "رقم الموبايل لازم يبدأ بـ 01 ويكون 11 رقمًا", 400);

        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Phone == digits, ct);
        if (string.Equals(req.ActionType, "DeleteData", StringComparison.OrdinalIgnoreCase))
        {
            // Section 11: Pseudonymisation — remove personal identity while keeping financial ledger intact
            if (customer is not null)
            {
                customer.Name = "عميل محذوف بناءً على طلبه";
                customer.Phone = $"DEL-{customer.Id.ToString("N")[..10]}";
                customer.Notes = null;
                customer.BirthDate = null;
                customer.MarketingOptOut = true;
            }
            var orders = await _db.OnlineOrders.Where(o => o.Phone == digits).ToListAsync(ct);
            foreach (var o in orders)
            {
                o.CustomerName = "عميل محذوف";
                o.Phone = "00000000000";
                o.Address = null;
                o.Notes = null;
            }
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = "عميل أونلاين",
                Action = "privacy.delete_data",
                Entity = nameof(Customer),
                EntityId = customer?.Id,
                AfterJson = JsonSerializer.Serialize(new { MaskedPhone = digits[^4..], req.Note })
            });
            await _db.SaveChangesAsync(ct);
            return AppResult<PrivacyActionResultDto>.Ok(new PrivacyActionResultDto(
                true, "تم تنفيذ طلب حذف البيانات الشخصية وإخفاء الهوية بنجاح (يُحتفظ بأرقام الفواتير المحاسبية فقط وفق القانون الضريبي)."));
        }

        // Default: OptOut from marketing & WhatsApp messages
        if (customer is not null)
            customer.MarketingOptOut = true;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = "عميل أونلاين",
            Action = "privacy.opt_out",
            Entity = nameof(Customer),
            EntityId = customer?.Id,
            AfterJson = JsonSerializer.Serialize(new { MaskedPhone = digits[^4..] })
        });
        await _db.SaveChangesAsync(ct);
        return AppResult<PrivacyActionResultDto>.Ok(new PrivacyActionResultDto(
            true, "تم إيقاف أي رسائل أو إشعارات تسويقية لهذا الرقم فورًا."));
    }

    public async Task<List<PromotionDto>> GetPromotionsAsync(CancellationToken ct = default)
    {
        var list = await _db.Promotions.AsNoTracking().ToListAsync(ct);
        return list.Select(p => new PromotionDto(p.Id, p.Name, p.Type, p.Value, p.ValueKind, p.TargetItemId, p.MinCartPiasters, p.IsActive)).ToList();
    }

    public async Task<AppResult<PromotionDto>> CreatePromotionAsync(CreatePromotionRequest req, CancellationToken ct = default)
    {
        var p = new Promotion
        {
            Name = req.Name.Trim(),
            Type = req.Type,
            Value = req.Value,
            ValueKind = req.ValueKind,
            TargetItemId = req.TargetItemId,
            MinCartPiasters = req.MinCartPiasters,
            IsActive = true
        };
        _db.Promotions.Add(p);
        await _db.SaveChangesAsync(ct);
        return AppResult<PromotionDto>.Ok(new PromotionDto(p.Id, p.Name, p.Type, p.Value, p.ValueKind, p.TargetItemId, p.MinCartPiasters, p.IsActive));
    }

    public async Task<CouponValidationDto> ValidateCouponAsync(string code, long cartTotalPiasters, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var clean = code.Trim().ToUpperInvariant();
        var coupon = await _db.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == clean && c.IsActive, ct);
        if (coupon is null || coupon.UsedCount >= coupon.MaxUses || now < coupon.StartsAt || now > coupon.EndsAt)
            return new CouponValidationDto(false, clean, "Amount", 0, 0, "الكوبون غير صالح أو منتهي");

        var disc = coupon.DiscountKind == "Percent"
            ? (long)Math.Round(cartTotalPiasters * (coupon.Value / 100.0), MidpointRounding.AwayFromZero)
            : Math.Min(cartTotalPiasters, coupon.Value);

        return new CouponValidationDto(true, clean, coupon.DiscountKind, coupon.Value, disc, "تم تطبيق الكوبون");
    }

    // ==================== ONLINE STORE & ORDERS (Section 6) ====================
    public async Task<PublicStoreDto> GetPublicStoreAsync(string? search = null, Guid? categoryId = null, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        var cats = await _catalog.GetCategoriesAsync(ct);
        var items = await _catalog.GetItemsAsync(search, categoryId, page: 1, pageSize: 150, ct: ct);
        var zones = await _db.DeliveryZones.AsNoTracking().ToListAsync(ct);

        // Retail only, available stock > 0
        var availableItems = items.Items.Where(i => i.IsActive && i.StockQuantity > 0).ToList();

        return new PublicStoreDto(
            settings.StoreName,
            settings.Phone,
            settings.TransferNumber,
            cats,
            zones.Select(z => new DeliveryZoneDto(z.Id, z.Name, z.FeePiasters, z.MinOrderPiasters, z.EtaText)).ToList(),
            availableItems);
    }

    public async Task<AppResult<OnlineOrderDto>> CreatePublicOrderAsync(CreateOnlineOrderRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.CustomerName) || string.IsNullOrWhiteSpace(req.Phone) || req.Lines.Count == 0)
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "الاسم والموبايل والأصناف مطلوبة", 400);

        var zone = req.ZoneId.HasValue
            ? await _db.DeliveryZones.AsNoTracking().FirstOrDefaultAsync(z => z.Id == req.ZoneId.Value, ct)
            : null;
        var fee = req.Fulfilment == "Delivery" ? (zone?.FeePiasters ?? 2000) : 0;

        var itemIds = req.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await _db.Items.Include(i => i.Prices).Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);

        var order = new OnlineOrder
        {
            BranchId = _tenant.BranchId,
            Code = $"ر{Random.Shared.Next(1000, 9999)}",
            CustomerName = req.CustomerName.Trim(),
            Phone = new string(req.Phone.Where(char.IsAsciiDigit).ToArray()),
            Address = req.Address,
            ZoneId = req.ZoneId,
            Fulfilment = req.Fulfilment,
            DeliveryFeePiasters = fee,
            Status = OnlineOrderStatus.AwaitingTransfer,
            TrackingToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(11)).ToLowerInvariant(),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(60),
            Notes = req.Notes
        };

        long subTotal = 0;
        foreach (var l in req.Lines)
        {
            if (l.Quantity <= 0 || !items.TryGetValue(l.ItemId, out var item)) continue;
            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == _tenant.BranchId && s.ItemId == item.Id, ct);
            if (stock is null || (stock.Quantity - stock.ReservedQuantity) < l.Quantity)
                return AppResult<OnlineOrderDto>.Fail("OUT_OF_STOCK", $"الكمية المطلوبة غير متاحة من: {item.NameAr}", 409);

            // Reserve stock for 60 minutes (Section 6)
            stock.ReservedQuantity += l.Quantity;

            var price = item.Prices.FirstOrDefault(p => p.PriceListId == RafeaConstants.RetailPriceListId)?.PricePiasters ?? 0;
            var lineTotal = (long)Math.Round(l.Quantity * price, MidpointRounding.AwayFromZero);
            subTotal += lineTotal;

            order.Lines.Add(new OnlineOrderLine
            {
                OrderId = order.Id,
                ItemId = item.Id,
                ItemNameAr = item.NameAr,
                Quantity = l.Quantity,
                UnitPricePiasters = price,
                LineTotalPiasters = lineTotal
            });
        }

        order.SubTotalPiasters = subTotal;
        order.TotalPiasters = subTotal + fee;
        _db.OnlineOrders.Add(order);
        _db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = order.Id,
            FromStatus = null,
            ToStatus = order.Status.ToString(),
            ChangedBy = "العميل",
            Note = "تم إنشاء الطلب"
        });
        await _db.SaveChangesAsync(ct);

        return AppResult<OnlineOrderDto>.Ok(MapOrder(order));
    }

    public async Task<AppResult<OnlineOrderDto>> UploadProofAsync(string orderCode, UploadProofRequest req, CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .FirstOrDefaultAsync(o => o.Code == orderCode, ct);

        if (order is null) return AppResult<OnlineOrderDto>.Fail("ORDER_NOT_FOUND", "الطلب غير موجود", 404);
        if (await _db.PaymentProofs.AnyAsync(p => p.FileHash == req.FileHash, ct))
            return AppResult<OnlineOrderDto>.Fail("PROOF_DUPLICATE", "تم استخدام صورة التحويل هذه في طلب آخر", 409);

        var proof = new PaymentProof
        {
            OrderId = order.Id,
            FileUrl = req.FileBase64OrName,
            FileHash = req.FileHash,
            TransactionRef = req.TransactionRef
        };
        order.PaymentProofPath = req.FileBase64OrName;
        order.PaymentProofAt = DateTimeOffset.UtcNow;
        order.TransferReference = req.TransactionRef;
        order.Status = OnlineOrderStatus.PaymentUnderReview;
        order.PaymentProofs.Add(proof);
        _db.PaymentProofs.Add(proof);
        await _db.SaveChangesAsync(ct);
        return AppResult<OnlineOrderDto>.Ok(MapOrder(order));
    }

    public async Task<AppResult<OnlineOrderDto>> UploadProofFileAsync(
        string orderCode,
        Stream fileStream,
        string fileName,
        long fileSize,
        string? transferRef,
        string webRootPath,
        CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.Code == orderCode, ct);

        if (order is null)
            return AppResult<OnlineOrderDto>.Fail("ORDER_NOT_FOUND", "الطلب غير موجود", 404);

        if (order.Status is not (OnlineOrderStatus.AwaitingTransfer or OnlineOrderStatus.PaymentUnderReview))
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID_STATE", "لا يمكن رفع إثبات تحويل لهذا الطلب في حالته الحالية", 409);

        if (fileSize < 1024)
            return AppResult<OnlineOrderDto>.Fail("PROOF_FILE_EMPTY", "ملف الصورة فارغ أو صغير جدًا", 400);

        if (fileSize > 5 * 1024 * 1024)
            return AppResult<OnlineOrderDto>.Fail("PROOF_TOO_LARGE", "حجم الصورة يتجاوز 5 ميجابايت", 413);

        using var ms = new MemoryStream();
        await fileStream.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        if (bytes.Length < 1024)
            return AppResult<OnlineOrderDto>.Fail("PROOF_FILE_EMPTY", "ملف الصورة فارغ أو صغير جدًا", 400);

        var (mime, ext) = DetectImageMagicBytes(bytes);
        if (mime is null)
            return AppResult<OnlineOrderDto>.Fail("PROOF_INVALID_TYPE", "نوع الملف غير مدعوم — ارفع صورة JPG أو PNG أو WEBP", 400);

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (await _db.PaymentProofs.AnyAsync(p => p.FileHash == hash, ct))
            return AppResult<OnlineOrderDto>.Fail("PROOF_DUPLICATE", "تم استخدام صورة التحويل هذه في طلب آخر", 409);

        var safeCode = new string(order.Code.Where(c => char.IsLetterOrDigit(c)).ToArray());
        if (string.IsNullOrWhiteSpace(safeCode)) safeCode = order.Id.ToString("N")[..6];
        var now = DateTimeOffset.UtcNow;
        var relDir = Path.Combine("proofs", now.ToString("yyyy"), now.ToString("MM"));
        var absDir = Path.Combine(webRootPath, relDir);
        Directory.CreateDirectory(absDir);

        var storedName = $"{safeCode}-{Guid.NewGuid():N}"[..Math.Min(safeCode.Length + 9, 32)] + ext;
        var absPath = Path.Combine(absDir, storedName);
        await File.WriteAllBytesAsync(absPath, bytes, ct);

        var publicUrl = "/" + Path.Combine(relDir, storedName).Replace('\\', '/');
        var cleanRef = string.IsNullOrWhiteSpace(transferRef) ? null : transferRef.Trim()[..Math.Min(transferRef.Trim().Length, 100)];
        var fromStatus = order.Status.ToString();

        order.PaymentProofPath = publicUrl;
        order.PaymentProofMime = mime;
        order.PaymentProofSize = bytes.Length;
        order.PaymentProofAt = now;
        order.TransferReference = cleanRef;
        order.Status = OnlineOrderStatus.PaymentUnderReview;

        var proof = new PaymentProof
        {
            OrderId = order.Id,
            FileUrl = publicUrl,
            FileHash = hash,
            TransactionRef = cleanRef,
            UploadedAt = now
        };
        order.PaymentProofs.Add(proof);
        _db.PaymentProofs.Add(proof);
        _db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = order.Id,
            FromStatus = fromStatus,
            ToStatus = order.Status.ToString(),
            ChangedBy = "العميل",
            Note = cleanRef is null ? "رفع صورة إثبات التحويل" : $"رفع إثبات التحويل — مرجع: {cleanRef}"
        });

        await _db.SaveChangesAsync(ct);
        return AppResult<OnlineOrderDto>.Ok(MapOrder(order));
    }

    public static (string? Mime, string Ext) DetectImageMagicBytes(byte[] bytes)
    {
        if (bytes.Length < 12) return (null, "");
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ("image/jpeg", ".jpg");
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return ("image/png", ".png");
        // WEBP: RIFF....WEBP
        if (bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return ("image/webp", ".webp");
        // HEIC/HEIF: ....ftyp
        if (bytes[4] == 'f' && bytes[5] == 't' && bytes[6] == 'y' && bytes[7] == 'p')
            return ("image/heic", ".heic");
        return (null, "");
    }

    public async Task<OnlineOrderDto?> TrackOrderAsync(string trackingToken, CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .AsNoTracking()
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.TrackingToken == trackingToken, ct);
        return order is null ? null : MapOrder(order);
    }

    public async Task<OnlineOrderDto?> TrackOrderByCodeAsync(string orderCode, string phoneLast4, CancellationToken ct = default)
    {
        var cleanCode = (orderCode ?? "").Trim();
        var cleanLast4 = new string((phoneLast4 ?? "").Where(char.IsAsciiDigit).ToArray());
        if (string.IsNullOrWhiteSpace(cleanCode) || cleanLast4.Length != 4)
            return null;

        var order = await _db.OnlineOrders
            .AsNoTracking()
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.Code == cleanCode, ct);

        if (order is null || order.Phone.Length < 4 || !order.Phone.EndsWith(cleanLast4, StringComparison.Ordinal))
            return null;

        return MapOrder(order);
    }

    public async Task<List<OnlineOrderDto>> GetOrdersAsync(string? status = null, CancellationToken ct = default)
    {
        var q = _db.OnlineOrders
            .AsNoTracking()
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<OnlineOrderStatus>(status, true, out var st))
            q = q.Where(o => o.Status == st);

        var list = (await q.ToListAsync(ct)).OrderByDescending(o => o.CreatedAt).ToList();
        return list.Select(MapOrder).ToList();
    }

    public async Task<AppResult<OnlineOrderDto>> VerifyPaymentAsync(Guid orderId, CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return AppResult<OnlineOrderDto>.Fail("ORDER_NOT_FOUND", "الطلب غير موجود", 404);
        if (order.PaymentProofs.Count == 0 && string.IsNullOrWhiteSpace(order.PaymentProofPath))
            return AppResult<OnlineOrderDto>.Fail("PAYMENT_PROOF_REQUIRED", "الطلب مش عليه إثبات تحويل", 409);

        var from = order.Status.ToString();
        order.Status = OnlineOrderStatus.Paid;
        foreach (var p in order.PaymentProofs)
        {
            p.VerifiedBy = _tenant.UserId;
            p.VerifiedAt = DateTimeOffset.UtcNow;
        }
        _db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = order.Id,
            FromStatus = from,
            ToStatus = order.Status.ToString(),
            ChangedBy = _tenant.UserId,
            Note = "تم تأكيد الدفع"
        });
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            Action = "orders.verify_payment",
            Entity = nameof(OnlineOrder),
            EntityId = order.Id,
            AfterJson = JsonSerializer.Serialize(new { order.Code, order.TotalPiasters })
        });
        await _db.SaveChangesAsync(ct);
        return AppResult<OnlineOrderDto>.Ok(MapOrder(order));
    }

    public async Task<AppResult<OnlineOrderDto>> RejectPaymentAsync(Guid orderId, string reason, CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return AppResult<OnlineOrderDto>.Fail("ORDER_NOT_FOUND", "الطلب غير موجود", 404);

        var from = order.Status.ToString();
        order.Status = OnlineOrderStatus.Rejected;
        foreach (var p in order.PaymentProofs) p.RejectionReason = reason;
        _db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = order.Id,
            FromStatus = from,
            ToStatus = order.Status.ToString(),
            ChangedBy = _tenant.UserId,
            Note = reason
        });
        await ReleaseReservationAsync(order, ct);
        await _db.SaveChangesAsync(ct);
        return AppResult<OnlineOrderDto>.Ok(MapOrder(order));
    }

    private static bool IsAllowedTransition(OnlineOrderStatus from, OnlineOrderStatus to)
    {
        if (from == to) return true;
        return (from, to) switch
        {
            (OnlineOrderStatus.AwaitingTransfer, OnlineOrderStatus.PaymentUnderReview or OnlineOrderStatus.Paid or OnlineOrderStatus.Rejected or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.PaymentUnderReview, OnlineOrderStatus.Paid or OnlineOrderStatus.Confirmed or OnlineOrderStatus.Rejected or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.Paid, OnlineOrderStatus.Confirmed or OnlineOrderStatus.Preparing or OnlineOrderStatus.Ready or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.Confirmed, OnlineOrderStatus.Preparing or OnlineOrderStatus.Ready or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.Preparing, OnlineOrderStatus.Ready or OnlineOrderStatus.OutForDelivery or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.Ready, OnlineOrderStatus.OutForDelivery or OnlineOrderStatus.Delivered or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.OutForDelivery, OnlineOrderStatus.Delivered or OnlineOrderStatus.Cancelled) => true,
            _ => false
        };
    }

    public async Task<AppResult<OnlineOrderDto>> UpdateStatusAsync(Guid orderId, string status, CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return AppResult<OnlineOrderDto>.Fail("ORDER_NOT_FOUND", "الطلب غير موجود", 404);
        if (!Enum.TryParse<OnlineOrderStatus>(status, true, out var next))
            return AppResult<OnlineOrderDto>.Fail("STATUS_INVALID", "حالة غير صالحة", 400);
        if (next == OnlineOrderStatus.Paid && order.PaymentProofs.Count == 0 && string.IsNullOrWhiteSpace(order.PaymentProofPath))
            return AppResult<OnlineOrderDto>.Fail("PAYMENT_PROOF_REQUIRED", "الطلب مش عليه إثبات تحويل", 409);
        if (!IsAllowedTransition(order.Status, next))
            return AppResult<OnlineOrderDto>.Fail("INVALID_ORDER_TRANSITION", $"لا يمكن نقل الطلب من {order.Status} إلى {next}", 409);

        var from = order.Status.ToString();
        order.Status = next;
        _db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = order.Id,
            FromStatus = from,
            ToStatus = next.ToString(),
            ChangedBy = _tenant.UserId,
            Note = null
        });
        if (next == OnlineOrderStatus.Cancelled)
        {
            await ReleaseReservationAsync(order, ct);
        }
        else if (next == OnlineOrderStatus.Delivered)
        {
            // Deduct final stock and release reservation
            foreach (var l in order.Lines)
            {
                var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == order.BranchId && s.ItemId == l.ItemId, ct);
                if (stock is not null)
                {
                    var before = stock.Quantity;
                    stock.ReservedQuantity = Math.Max(0, stock.ReservedQuantity - l.Quantity);
                    stock.Quantity -= l.Quantity;
                    _db.StockMovements.Add(new StockMovement
                    {
                        BranchId = order.BranchId,
                        ItemId = l.ItemId,
                        Type = StockMovementType.Sale,
                        QuantityDelta = -l.Quantity,
                        QuantityBefore = before,
                        QuantityAfter = stock.Quantity,
                        ReferenceType = "OnlineOrder",
                        ReferenceId = order.Id,
                        Note = $"تسليم طلب أونلاين {order.Code}",
                        UserId = _tenant.UserId
                    });
                }
            }
        }
        await _db.SaveChangesAsync(ct);
        return AppResult<OnlineOrderDto>.Ok(MapOrder(order));
    }

    public async Task<int> CancelExpiredOrdersAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = (await _db.OnlineOrders
            .Include(o => o.Lines)
            .Where(o => o.Status == OnlineOrderStatus.AwaitingTransfer)
            .ToListAsync(ct))
            .Where(o => o.ExpiresAt <= now)
            .ToList();

        foreach (var o in expired)
        {
            o.Status = OnlineOrderStatus.Cancelled;
            await ReleaseReservationAsync(o, ct);
        }
        if (expired.Count > 0) await _db.SaveChangesAsync(ct);
        return expired.Count;
    }

    private async Task ReleaseReservationAsync(OnlineOrder order, CancellationToken ct)
    {
        foreach (var l in order.Lines)
        {
            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == order.BranchId && s.ItemId == l.ItemId, ct);
            if (stock is not null)
                stock.ReservedQuantity = Math.Max(0, stock.ReservedQuantity - l.Quantity);
        }
    }

    private static OnlineOrderDto MapOrder(OnlineOrder o)
    {
        var payStatus = o.Status switch
        {
            OnlineOrderStatus.Paid or OnlineOrderStatus.Confirmed or OnlineOrderStatus.Preparing or OnlineOrderStatus.Ready or OnlineOrderStatus.OutForDelivery or OnlineOrderStatus.Delivered => "Paid",
            OnlineOrderStatus.PaymentUnderReview => "UnderReview",
            OnlineOrderStatus.Rejected => "Unpaid",
            _ => string.IsNullOrWhiteSpace(o.PaymentProofPath) && o.PaymentProofs.Count == 0 ? "AwaitingProof" : "UnderReview"
        };
        var history = o.StatusHistory
            .OrderBy(h => h.At)
            .Select(h => new OrderStatusHistoryDto(h.FromStatus, h.ToStatus, h.ChangedBy, h.Note, h.At))
            .ToList();
        return new OnlineOrderDto(
            o.Id, o.Code, o.CustomerName, o.Phone, o.Address, o.Fulfilment,
            o.SubTotalPiasters, o.DeliveryFeePiasters, o.TotalPiasters,
            o.Status.ToString(), o.TrackingToken, o.ExpiresAt, o.CreatedAt, o.Notes,
            o.Lines.Select(l => new OnlineOrderLineDto(l.ItemId, l.ItemNameAr, l.Quantity, l.UnitPricePiasters, l.LineTotalPiasters)).ToList(),
            o.PaymentProofs.Select(p => new PaymentProofDto(p.Id, p.FileUrl, p.TransactionRef, p.UploadedAt, p.VerifiedBy, p.RejectionReason)).ToList(),
            o.PaymentProofPath ?? o.PaymentProofs.FirstOrDefault()?.FileUrl,
            payStatus,
            o.DriverName,
            o.DriverPhone,
            history);
    }

    // ==================== REPORTS, AUDIT & SETTINGS ====================
    public async Task<DashboardReportDto> GetDashboardAsync(CancellationToken ct = default)
    {
        var today = DateTimeOffset.UtcNow.Date;
        var sales = await _db.Sales.AsNoTracking().Include(s => s.Lines).Where(s => s.Status == SaleStatus.Completed).ToListAsync(ct);

        var todaySales = sales.Where(s => s.CreatedAt.Date == today).ToList();
        var yestSales = sales.Where(s => s.CreatedAt.Date == today.AddDays(-1)).ToList();

        long todaySum = todaySales.Sum(s => s.TotalPiasters);
        long yestSum = yestSales.Sum(s => s.TotalPiasters);
        int count = todaySales.Count;
        long avg = count > 0 ? todaySum / count : 0;

        var stocks = await _db.StockLevels.AsNoTracking().Include(s => s.Item).Where(s => s.BranchId == _tenant.BranchId).ToListAsync(ct);
        int lowCount = stocks.Count(s => s.Item is not null && s.Quantity <= s.Item.ReorderLevel);

        var todayDate = DateOnly.FromDateTime(DateTime.UtcNow);
        int expCount = await _db.ItemBatches.AsNoTracking()
            .CountAsync(b => b.BranchId == _tenant.BranchId && b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate <= todayDate.AddDays(30), ct);

        int pendingOrders = await _db.OnlineOrders.AsNoTracking().CountAsync(o => o.Status == OnlineOrderStatus.AwaitingTransfer, ct);

        return new DashboardReportDto(todaySum, yestSum, count, avg, (long)(todaySum * 0.20), lowCount, expCount, pendingOrders);
    }

    public async Task<SalesReportDto> GetSalesReportAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default)
    {
        var all = await _db.Sales.AsNoTracking().Where(s => s.Status == SaleStatus.Completed).ToListAsync(ct);
        if (from.HasValue) all = all.Where(s => s.CreatedAt >= from.Value).ToList();
        if (to.HasValue) all = all.Where(s => s.CreatedAt <= to.Value).ToList();

        var rows = all
            .GroupBy(s => s.PriceListName)
            .Select(g => new SalesReportRowDto(g.Key, g.Count(), g.Sum(x => x.TotalPiasters), g.Sum(x => x.TaxTotalPiasters)))
            .ToList();

        return new SalesReportDto(all.Sum(s => s.TotalPiasters), all.Sum(s => s.TaxTotalPiasters), all.Count, rows);
    }

    public async Task<ChangeReportDto> GetChangeReportAsync(CancellationToken ct = default)
    {
        var events = await _db.ChangeEvents.AsNoTracking().ToListAsync(ct);
        var reqs = await _float.GetChangeRequestsAsync(ct);
        var delivered = reqs.Where(r => r.DelaySeconds.HasValue).ToList();
        var avgWait = delivered.Count > 0 ? delivered.Average(r => r.DelaySeconds!.Value) : 0;

        return new ChangeReportDto(
            events.Count(e => e.Type == "LowFloat"),
            events.Count(e => e.Type == "NoChangeForNote"),
            reqs.Count,
            Math.Round(avgWait, 1),
            reqs.Take(20).ToList());
    }

    public async Task<List<AuditLogDto>> GetAuditLogsAsync(int take = 50, CancellationToken ct = default)
    {
        var list = (await _db.AuditLogs.AsNoTracking().ToListAsync(ct))
            .OrderByDescending(a => a.At)
            .Take(take)
            .ToList();
        return list.Select(a => new AuditLogDto(a.Id, a.UserId, a.Action, a.Entity, a.AfterJson, a.At)).ToList();
    }

    public async Task<StoreSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var rec = await _db.StoreSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "general", ct);
        if (rec is not null)
        {
            var dto = JsonSerializer.Deserialize<StoreSettingsDto>(rec.ValueJson);
            if (dto is not null) return dto;
        }
        return new StoreSettingsDto("سوبر ماركت الرافع", "01013818318", "01013818318", 14m, false);
    }

    public async Task<StoreSettingsDto> UpdateSettingsAsync(StoreSettingsDto settings, CancellationToken ct = default)
    {
        var rec = await _db.StoreSettings.FirstOrDefaultAsync(s => s.Key == "general", ct);
        var beforeJson = rec?.ValueJson;
        var json = JsonSerializer.Serialize(settings);
        if (rec is null)
        {
            _db.StoreSettings.Add(new StoreSetting { Key = "general", ValueJson = json, GroupName = "store", LabelAr = "إعدادات عامة", UpdatedBy = _tenant.UserId });
        }
        else
        {
            rec.ValueJson = json;
            rec.UpdatedBy = _tenant.UserId;
        }
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            Action = "settings.update",
            Entity = nameof(StoreSetting),
            BeforeJson = beforeJson,
            AfterJson = json
        });
        await _db.SaveChangesAsync(ct);
        return settings;
    }

    public async Task<List<SettingEntryDto>> GetAllSettingsAsync(CancellationToken ct = default)
    {
        var list = await _db.StoreSettings
            .AsNoTracking()
            .Where(s => s.Key != "general")
            .OrderBy(s => s.GroupName)
            .ThenBy(s => s.Key)
            .ToListAsync(ct);

        return list.Select(s => new SettingEntryDto(
            s.Key,
            s.IsSecret && !string.IsNullOrEmpty(s.ValueJson) ? "••••••••" : s.ValueJson,
            s.ValueType,
            s.GroupName,
            s.LabelAr,
            s.IsSecret,
            s.UpdatedAt)).ToList();
    }

    public async Task<List<SettingEntryDto>> UpdateSettingEntriesAsync(Dictionary<string, string> updates, CancellationToken ct = default)
    {
        var keys = updates.Keys.ToList();
        var existing = await _db.StoreSettings.Where(s => keys.Contains(s.Key)).ToListAsync(ct);
        foreach (var kv in updates)
        {
            var rec = existing.FirstOrDefault(s => s.Key == kv.Key);
            if (rec is null) continue;
            if (rec.IsSecret && kv.Value == "••••••••") continue;

            var before = rec.ValueJson;
            if (string.Equals(before, kv.Value, StringComparison.Ordinal)) continue;

            rec.ValueJson = kv.Value;
            rec.UpdatedBy = _tenant.UserId;
            rec.UpdatedAt = DateTimeOffset.UtcNow;

            _db.AuditLogs.Add(new AuditLog
            {
                UserId = _tenant.UserId,
                Action = "settings.update_key",
                Entity = nameof(StoreSetting),
                BeforeJson = JsonSerializer.Serialize(new { rec.Key, value = rec.IsSecret ? "***" : before }),
                AfterJson = JsonSerializer.Serialize(new { rec.Key, value = rec.IsSecret ? "***" : kv.Value })
            });
        }
        await _db.SaveChangesAsync(ct);
        return await GetAllSettingsAsync(ct);
    }

    public async Task<PublicBrandingDto> GetPublicBrandingAsync(CancellationToken ct = default)
    {
        var rows = await _db.StoreSettings
            .AsNoTracking()
            .Where(s => s.Key == "store.name" || s.Key == "brand.logo" || s.Key == "brand.primary" || s.Key == "brand.theme")
            .ToDictionaryAsync(s => s.Key, s => s.ValueJson, ct);

        return new PublicBrandingDto(
            rows.GetValueOrDefault("store.name", "سوبر ماركت الرافع"),
            rows.GetValueOrDefault("brand.logo", ""),
            rows.GetValueOrDefault("brand.primary", "#9096F8"),
            rows.GetValueOrDefault("brand.theme", "light"));
    }
}
