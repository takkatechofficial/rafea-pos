using System.Data;
using System.Globalization;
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
        var phones = list.Select(c => c.Phone).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        var spendByPhone = phones.Count == 0
            ? new Dictionary<string, (long Total, int Count)>()
            : (await _db.Sales
                .AsNoTracking()
                .Where(s => s.Status == SaleStatus.Completed && s.CustomerPhone != null && phones.Contains(s.CustomerPhone))
                .Select(s => new { s.CustomerPhone, s.TotalPiasters })
                .ToListAsync(ct))
                .GroupBy(s => s.CustomerPhone!)
                .ToDictionary(g => g.Key, g => (Total: g.Sum(x => x.TotalPiasters), Count: g.Count()));

        return list.Select(c =>
        {
            var stats = spendByPhone.GetValueOrDefault(c.Phone);
            return new CustomerDto(c.Id, c.Phone, c.Name, c.CreditLimitPiasters, c.BalancePiasters, c.Points, c.MarketingOptOut, c.PriceListId, stats.Total, stats.Count);
        }).ToList();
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
        var digits = new string((req.Phone ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 11 || !digits.StartsWith("01", StringComparison.Ordinal))
            return AppResult<PrivacyActionResultDto>.Fail("PHONE_INVALID", "رقم الموبايل لازم يبدأ بـ 01 ويكون 11 رقمًا", 400);
        if ((req.Note?.Length ?? 0) > 500)
            return AppResult<PrivacyActionResultDto>.Fail("PRIVACY_REQUEST_INVALID", "الملاحظة أطول من المسموح", 400);

        var action = (req.ActionType ?? string.Empty).Trim();
        if (string.Equals(action, "DeleteData", StringComparison.OrdinalIgnoreCase))
        {
            // A public phone-number submission is not proof of ownership. Do not allow remote data erasure without verification.
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = "عميل أونلاين",
                Action = "privacy.delete_data_verification_required",
                Entity = nameof(Customer),
                AfterJson = JsonSerializer.Serialize(new { MaskedPhone = digits[^4..] })
            });
            await _db.SaveChangesAsync(ct);
            return AppResult<PrivacyActionResultDto>.Fail(
                "PRIVACY_VERIFICATION_REQUIRED",
                "طلب حذف البيانات يتطلب التحقق من ملكية رقم الموبايل أولًا؛ لم يتم حذف أي بيانات. تواصل مع إدارة المتجر عبر قناة موثقة.",
                403);
        }

        if (!string.Equals(action, "OptOut", StringComparison.OrdinalIgnoreCase))
            return AppResult<PrivacyActionResultDto>.Fail("PRIVACY_ACTION_INVALID", "نوع طلب الخصوصية غير صحيح", 400);

        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Phone == digits, ct);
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
        var webSettings = await _db.StoreSettings.AsNoTracking()
            .Where(s => s.GroupName == "web" || s.Key == "store.name" || s.Key == "store.phone" || s.Key == "pay.transferNumber")
            .ToDictionaryAsync(s => s.Key, s => s.ValueJson, StringComparer.OrdinalIgnoreCase, ct);
        string WebValue(string key, string fallback) => webSettings.TryGetValue(key, out var value) ? value.Trim().Trim('"') : fallback;
        bool WebBool(string key, bool fallback) => bool.TryParse(WebValue(key, fallback.ToString()), out var value) ? value : fallback;
        var template = WebValue("web.template", "premium-grid");
        if (template is not ("premium-grid" or "compact-catalog" or "deals-first")) template = "premium-grid";
        var accent = WebValue("web.accentColor", "#0D9488");
        if (!System.Text.RegularExpressions.Regex.IsMatch(accent, "^#[0-9A-Fa-f]{6}$")) accent = "#0D9488";

        // Do not leak internal cost, wholesale prices, exact stock, barcodes or purchasing metadata to anonymous visitors.
        var availableItems = items.Items
            .Where(i => i.IsActive && i.StockQuantity > 0)
            .Select(i => i with
            {
                RequiresBatch = false,
                ShelfLifeDays = null,
                ReorderLevel = 0,
                LastCostPiasters = 0,
                TaxRatePercent = 0,
                IsFavorite = false,
                StockQuantity = 1,
                IsExpired = false,
                Prices = new ItemPriceSummaryDto(i.Prices.RetailPiasters, 0, false, 0),
                Barcodes = new List<ItemBarcodeDto>(),
                Units = new List<ItemUnitDto>()
            })
            .ToList();

        return new PublicStoreDto(
            WebValue("store.name", settings.StoreName),
            WebValue("store.phone", settings.Phone),
            WebValue("pay.transferNumber", settings.TransferNumber),
            cats,
            zones.Select(z => new DeliveryZoneDto(z.Id, z.Name, z.FeePiasters, z.MinOrderPiasters, z.EtaText)).ToList(),
            availableItems,
            template,
            WebValue("web.heroTitle", "كل احتياجات بيتك في مكان واحد"),
            WebValue("web.heroSubtitle", "اطلب بسهولة واستلم من الفرع أو لباب البيت"),
            accent,
            WebBool("web.showCategories", true),
            WebBool("web.showOffers", true),
            WebBool("web.showTrackOrder", true),
            WebBool("web.showLogin", true));
    }

    public async Task<AppResult<OnlineOrderDto>> CreatePublicOrderAsync(CreateOnlineOrderRequest req, CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0 || req.Lines.Count > 50 || req.Lines.Any(line => line is null))
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "أضف من صنف واحد إلى 50 صنفًا كحد أقصى", 400);

        // Stock reads and reservations must commit together so concurrent checkouts cannot oversell.
        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var customerName = (req.CustomerName ?? string.Empty).Trim();
        var phone = new string((req.Phone ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        var fulfilment = (req.Fulfilment ?? string.Empty).Trim();
        if (customerName.Length is < 2 or > 120 || phone.Length != 11 || !phone.StartsWith("01", StringComparison.Ordinal))
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "الاسم ورقم الموبايل المصري الصحيح مطلوبان", 400);
        if (fulfilment is not ("Delivery" or "Pickup"))
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "اختار توصيل أو استلام من الفرع", 400);
        if ((req.Address?.Length ?? 0) > 400 || (req.Notes?.Length ?? 0) > 500)
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "العنوان أو الملاحظات أطول من المسموح", 400);

        var zone = req.ZoneId.HasValue
            ? await _db.DeliveryZones.AsNoTracking().FirstOrDefaultAsync(z => z.Id == req.ZoneId.Value, ct)
            : fulfilment == "Delivery"
                ? await _db.DeliveryZones.AsNoTracking().OrderBy(z => z.Name).FirstOrDefaultAsync(ct)
                : null;
        if (req.ZoneId.HasValue && zone is null)
            return AppResult<OnlineOrderDto>.Fail("DELIVERY_ZONE_INVALID", "منطقة التوصيل غير صحيحة", 400);
        if (fulfilment == "Delivery" && string.IsNullOrWhiteSpace(req.Address))
            return AppResult<OnlineOrderDto>.Fail("ADDRESS_REQUIRED", "عنوان التوصيل مطلوب", 400);
        if (fulfilment == "Pickup" && req.ZoneId.HasValue)
            return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "لا تختار منطقة توصيل مع الاستلام من الفرع", 400);
        var fee = fulfilment == "Delivery" ? (zone?.FeePiasters ?? 2000) : 0;

        var normalizedLines = new List<OnlineOrderLineInput>();
        foreach (var line in req.Lines)
        {
            if (line.Quantity <= 0 || line.Quantity > 1000 || decimal.Round(line.Quantity, 3) != line.Quantity)
                return AppResult<OnlineOrderDto>.Fail("ORDER_INVALID", "كمية أحد الأصناف غير صحيحة", 400);
        }
        normalizedLines = req.Lines
            .GroupBy(line => line.ItemId)
            .Select(group => new OnlineOrderLineInput(group.Key, group.Sum(line => line.Quantity)))
            .ToList();

        var itemIds = normalizedLines.Select(l => l.ItemId).ToList();
        var items = await _db.Items
            .Include(i => i.Prices)
            .Where(i => itemIds.Contains(i.Id) && i.IsActive)
            .ToDictionaryAsync(i => i.Id, ct);
        if (items.Count != itemIds.Count)
            return AppResult<OnlineOrderDto>.Fail("ITEM_UNAVAILABLE", "أحد الأصناف غير متاح حاليًا", 409);

        // Short order numbers restart every Cairo business day (001..999).
        // The checkout transaction is Serializable so simultaneous requests cannot allocate the same sequence.
        var orderNow = DateTimeOffset.UtcNow;
        var cairoZone = ResolveCairoTimeZone();
        var cairoNow = TimeZoneInfo.ConvertTime(orderNow, cairoZone);
        var cairoDate = DateOnly.FromDateTime(cairoNow.DateTime);
        var utcStart = CairoDateBoundaryUtc(cairoDate, cairoZone);
        var utcEnd = CairoDateBoundaryUtc(cairoDate.AddDays(1), cairoZone);
        var todayCodes = await _db.OnlineOrders.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.TenantId == _tenant.TenantId && o.BranchId == _tenant.BranchId && o.CreatedAt >= utcStart && o.CreatedAt < utcEnd)
            .Select(o => o.Code)
            .ToListAsync(ct);
        var highestToday = todayCodes
            .Select(code => int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        if (highestToday >= 999)
            return AppResult<OnlineOrderDto>.Fail("ORDER_DAILY_LIMIT", "وصل المحل للحد الأقصى 999 طلبًا اليوم. تواصل مع الإدارة.", 409);
        var nextOrderNumber = (highestToday + 1).ToString("D3", CultureInfo.InvariantCulture);

        var order = new OnlineOrder
        {
            BranchId = _tenant.BranchId,
            CreatedAt = orderNow,
            Code = nextOrderNumber,
            CustomerName = customerName,
            Phone = phone,
            Address = req.Address?.Trim(),
            ZoneId = zone?.Id,
            Fulfilment = fulfilment,
            DeliveryFeePiasters = fee,
            Status = OnlineOrderStatus.AwaitingTransfer,
            TrackingToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(60),
            Notes = req.Notes?.Trim()
        };

        long subTotal = 0;
        var stocksToReserve = new Dictionary<Guid, StockLevel>();
        foreach (var line in normalizedLines)
        {
            var item = items[line.ItemId];
            var stock = await _db.StockLevels.FirstOrDefaultAsync(s => s.BranchId == _tenant.BranchId && s.ItemId == item.Id, ct);
            if (stock is null || (stock.Quantity - stock.ReservedQuantity) < line.Quantity)
                return AppResult<OnlineOrderDto>.Fail("OUT_OF_STOCK", $"الكمية المطلوبة غير متاحة من: {item.NameAr}", 409);
            stocksToReserve[item.Id] = stock;

            var price = item.Prices.FirstOrDefault(p => p.PriceListId == RafeaConstants.RetailPriceListId)?.PricePiasters ?? 0;
            if (price <= 0)
                return AppResult<OnlineOrderDto>.Fail("ITEM_PRICE_INVALID", $"سعر الصنف غير مضبوط: {item.NameAr}", 409);

            var lineTotal = checked((long)Math.Round(line.Quantity * price, MidpointRounding.AwayFromZero));
            subTotal = checked(subTotal + lineTotal);

            order.Lines.Add(new OnlineOrderLine
            {
                OrderId = order.Id,
                ItemId = item.Id,
                ItemNameAr = item.NameAr,
                Quantity = line.Quantity,
                UnitPricePiasters = price,
                LineTotalPiasters = lineTotal
            });
        }

        if (zone is not null && subTotal < zone.MinOrderPiasters)
            return AppResult<OnlineOrderDto>.Fail("MINIMUM_ORDER_NOT_MET", "إجمالي الطلب أقل من الحد الأدنى لمنطقة التوصيل", 400);

        var total = checked(subTotal + fee);
        foreach (var line in normalizedLines)
            stocksToReserve[line.ItemId].ReservedQuantity += line.Quantity;

        order.SubTotalPiasters = subTotal;
        order.TotalPiasters = total;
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
        // DbContext stamps CreatedAt at persistence time. Restore the same timestamp used
        // for the Cairo daily sequence so a checkout crossing midnight cannot be assigned
        // to the previous day's three-digit number and stored under the next day.
        if (order.CreatedAt != orderNow)
        {
            order.CreatedAt = orderNow;
            await _db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);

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
        string trackingToken,
        Stream fileStream,
        string fileName,
        long fileSize,
        string? transferRef,
        string storageRootPath,
        CancellationToken ct = default)
    {
        var order = await _db.OnlineOrders
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.TrackingToken == trackingToken, ct);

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
            return AppResult<OnlineOrderDto>.Fail("PROOF_INVALID_TYPE", "نوع الملف غير مدعوم — ارفع صورة JPG أو PNG أو WEBP أو HEIC/HEIF", 400);

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (await _db.PaymentProofs.AnyAsync(p => p.FileHash == hash, ct))
            return AppResult<OnlineOrderDto>.Fail("PROOF_DUPLICATE", "تم استخدام صورة التحويل هذه في طلب آخر", 409);

        var safeCode = new string(order.Code.Where(c => char.IsLetterOrDigit(c)).ToArray());
        if (string.IsNullOrWhiteSpace(safeCode)) safeCode = order.Id.ToString("N")[..6];
        var now = DateTimeOffset.UtcNow;
        var relDir = Path.Combine("proofs", now.ToString("yyyy"), now.ToString("MM"));
        var absDir = Path.Combine(storageRootPath, relDir);
        Directory.CreateDirectory(absDir);

        var storedName = $"{safeCode}-{Guid.NewGuid():N}{ext}";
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
        return AppResult<OnlineOrderDto>.Ok(MapPublicOrder(order));
    }

    public static (string? Mime, string Ext) DetectImageMagicBytes(byte[] bytes)
    {
        if (bytes.Length < 16) return (null, "");
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ("image/jpeg", ".jpg");
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return ("image/png", ".png");
        // WEBP: RIFF....WEBP
        if (bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return ("image/webp", ".webp");
        // HEIC/HEIF: ISO-BMFF ftyp with a recognized HEIF brand.
        if (bytes[4] == 'f' && bytes[5] == 't' && bytes[6] == 'y' && bytes[7] == 'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(bytes, 8, 4);
            if (brand is "heic" or "heix" or "hevc" or "hevx")
                return ("image/heic", ".heic");
            if (brand is "mif1" or "msf1")
                return ("image/heif", ".heif");
        }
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
        return order is null ? null : MapPublicOrder(order);
    }

    public async Task<OnlineOrderDto?> TrackOrderByCodeAsync(string orderCode, string phoneLast4, DateOnly? orderDate = null, CancellationToken ct = default)
    {
        var cleanCode = (orderCode ?? "").Trim();
        var cleanLast4 = new string((phoneLast4 ?? "").Where(char.IsAsciiDigit).ToArray());
        if (string.IsNullOrWhiteSpace(cleanCode) || cleanLast4.Length != 4)
            return null;

        var cairoZone = ResolveCairoTimeZone();
        var requestedDate = orderDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, cairoZone).DateTime);
        var utcStart = CairoDateBoundaryUtc(requestedDate, cairoZone);
        var utcEnd = CairoDateBoundaryUtc(requestedDate.AddDays(1), cairoZone);
        var order = await _db.OnlineOrders
            .AsNoTracking()
            .Include(o => o.Lines)
            .Include(o => o.PaymentProofs)
            .Include(o => o.StatusHistory)
            .Where(o => o.Code == cleanCode && o.Phone.Length >= 4 && o.Phone.EndsWith(cleanLast4)
                && o.CreatedAt >= utcStart && o.CreatedAt < utcEnd)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync(ct);

        return order is null ? null : MapPublicOrder(order);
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
        if (order.Status is not (OnlineOrderStatus.AwaitingTransfer or OnlineOrderStatus.PaymentUnderReview))
            return AppResult<OnlineOrderDto>.Fail("PAYMENT_STATE_INVALID", "لا يمكن مراجعة الدفع في حالة الطلب الحالية", 409);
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
        if (order.Status is not (OnlineOrderStatus.AwaitingTransfer or OnlineOrderStatus.PaymentUnderReview))
            return AppResult<OnlineOrderDto>.Fail("PAYMENT_STATE_INVALID", "لا يمكن رفض إثبات الدفع في حالة الطلب الحالية", 409);
        if (string.IsNullOrWhiteSpace(reason))
            return AppResult<OnlineOrderDto>.Fail("REJECTION_REASON_REQUIRED", "اكتب سبب رفض التحويل", 400);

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
            (OnlineOrderStatus.AwaitingTransfer, OnlineOrderStatus.PaymentUnderReview or OnlineOrderStatus.Rejected or OnlineOrderStatus.Cancelled) => true,
            (OnlineOrderStatus.PaymentUnderReview, OnlineOrderStatus.Rejected or OnlineOrderStatus.Cancelled) => true,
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
        if (next == OnlineOrderStatus.Paid)
            return AppResult<OnlineOrderDto>.Fail("PAYMENT_REQUIRES_VERIFICATION", "تأكيد الدفع لازم يتم من شاشة مراجعة إثبات التحويل", 403);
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

    private static OnlineOrderDto MapPublicOrder(OnlineOrder o)
    {
        var full = MapOrder(o);
        // Public tracking does not need the customer's contact/address or proof-file URLs.
        var publicHistory = full.History?.Select(h => new OrderStatusHistoryDto(h.FromStatus, h.ToStatus, "", null, h.At)).ToList();
        return full with
        {
            CustomerName = "العميل",
            Phone = "",
            Address = null,
            Notes = null,
            TrackingToken = "",
            Proofs = new List<PaymentProofDto>(),
            PaymentProofPath = (full.PaymentProofPath is not null || full.Proofs.Count > 0) ? "uploaded" : null,
            DriverName = null,
            DriverPhone = null,
            History = publicHistory
        };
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

    private static DateTimeOffset CairoDateBoundaryUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        // Some time zones move clocks at midnight. Move to the first valid minute on that date.
        for (var i = 0; zone.IsInvalidTime(local) && i < 180; i++) local = local.AddMinutes(1);
        if (zone.IsInvalidTime(local))
            throw new InvalidOperationException("تعذر حساب بداية اليوم بتوقيت القاهرة.");
        if (zone.IsAmbiguousTime(local))
        {
            // The larger UTC offset represents the first occurrence of an ambiguous local time.
            var offset = zone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(local, offset).ToUniversalTime();
        }
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static TimeZoneInfo ResolveCairoTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"); }
        catch (TimeZoneNotFoundException)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time"); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            { throw new InvalidOperationException("تعذر تحديد المنطقة الزمنية للقاهرة لإنشاء رقم الطلب اليومي بأمان.", ex); }
        }
        catch (InvalidTimeZoneException) { throw new InvalidOperationException("إعداد المنطقة الزمنية للقاهرة غير صالح."); }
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
