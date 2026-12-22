using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Common;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Barcode;
using Rafea.Shared.Dtos;
using Rafea.Shared.Money;
using Rafea.Shared.Text;

namespace Rafea.Infrastructure.Services;

public sealed class CatalogService : ICatalogService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;

    public CatalogService(RafeaDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<List<CategoryDto>> GetCategoriesAsync(CancellationToken ct = default)
    {
        var counts = await _db.Items
            .GroupBy(i => i.CategoryId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key ?? Guid.Empty, x => x.Count, ct);

        var cats = await _db.Categories
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.NameAr)
            .ToListAsync(ct);

        return cats.Select(c => new CategoryDto(
            c.Id, c.NameAr, c.NameEn, c.SortOrder,
            counts.TryGetValue(c.Id, out var cnt) ? cnt : 0)).ToList();
    }

    public async Task<List<PriceListDto>> GetPriceListsAsync(CancellationToken ct = default)
    {
        var lists = await _db.PriceLists
            .OrderBy(p => p.Kind)
            .ToListAsync(ct);

        return lists.Select(p => new PriceListDto(
            p.Id, p.Name, p.Kind.ToString(), p.IsDefault, p.IsAutoDerived)).ToList();
    }

    public async Task<PagedResult<ItemDto>> GetItemsAsync(
        string? search = null,
        Guid? categoryId = null,
        string? filter = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var query = _db.Items
            .AsNoTracking()
            .AsSplitQuery()
            .Include(i => i.Category)
            .Include(i => i.TaxRate)
            .Include(i => i.Barcodes)
            .Include(i => i.Units)
            .Include(i => i.Prices)
            .AsQueryable();

        if (categoryId.HasValue && categoryId.Value != Guid.Empty)
            query = query.Where(i => i.CategoryId == categoryId.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalized = ArabicNormalizer.NormalizeForSearch(search);
            var cleanBarcode = BarcodeEngine.Clean(search);
            query = query.Where(i =>
                i.SearchText.Contains(normalized) ||
                i.Code.Contains(cleanBarcode) ||
                (i.PluCode != null && i.PluCode.Contains(cleanBarcode)) ||
                i.Barcodes.Any(b => b.Barcode.Contains(cleanBarcode)));
        }

        var filterKey = filter?.Trim().ToLowerInvariant();
        if (filterKey == "favorite")
            query = query.Where(i => i.IsFavorite);

        var items = await query
            .OrderByDescending(i => i.IsFavorite)
            .ThenBy(i => i.NameAr)
            .ToListAsync(ct);

        var itemIds = items.Select(i => i.Id).ToList();
        var stockMap = await _db.StockLevels
            .AsNoTracking()
            .Where(s => s.BranchId == _tenant.BranchId && itemIds.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, s => s.Quantity, ct);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var expiringSet = await _db.ItemBatches
            .AsNoTracking()
            .Where(b => b.BranchId == _tenant.BranchId && itemIds.Contains(b.ItemId) && b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate <= today.AddDays(30))
            .Select(b => b.ItemId)
            .Distinct()
            .ToListAsync(ct);
        var expiredSet = await _db.ItemBatches
            .AsNoTracking()
            .Where(b => b.BranchId == _tenant.BranchId && itemIds.Contains(b.ItemId) && b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate < today)
            .Select(b => b.ItemId)
            .Distinct()
            .ToListAsync(ct);

        var priceLists = await _db.PriceLists.AsNoTracking().ToListAsync(ct);

        var mapped = items
            .Select(i => MapItem(
                i,
                priceLists,
                stockMap.TryGetValue(i.Id, out var qty) ? qty : 0m,
                expiredSet.Contains(i.Id)))
            .ToList();

        if (filterKey == "low")
            mapped = mapped.Where(i => i.StockQuantity <= i.ReorderLevel).ToList();
        else if (filterKey == "expiring")
            mapped = mapped.Where(i => expiringSet.Contains(i.Id)).ToList();

        var total = mapped.Count;
        var paged = mapped.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new PagedResult<ItemDto>(paged, page, pageSize, total);
    }

    public async Task<ItemDto?> GetItemByIdAsync(Guid id, CancellationToken ct = default)
    {
        var item = await _db.Items
            .AsNoTracking()
            .Include(i => i.Category)
            .Include(i => i.TaxRate)
            .Include(i => i.Barcodes)
            .Include(i => i.Units)
            .Include(i => i.Prices)
            .FirstOrDefaultAsync(i => i.Id == id, ct);

        if (item is null) return null;

        var stock = await _db.StockLevels
            .AsNoTracking()
            .Where(s => s.BranchId == _tenant.BranchId && s.ItemId == id)
            .Select(s => s.Quantity)
            .FirstOrDefaultAsync(ct);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var isExpired = await _db.ItemBatches
            .AsNoTracking()
            .AnyAsync(b => b.BranchId == _tenant.BranchId && b.ItemId == id && b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate < today, ct);

        var priceLists = await _db.PriceLists.AsNoTracking().ToListAsync(ct);
        return MapItem(item, priceLists, stock, isExpired);
    }

    public async Task<AppResult<BarcodeLookupResultDto>> LookupBarcodeAsync(
        string rawBarcode,
        Guid? priceListId = null,
        ScaleBarcodeSettings? scaleSettings = null,
        CancellationToken ct = default)
    {
        var parsed = BarcodeEngine.Parse(rawBarcode, scaleSettings);
        if (!string.IsNullOrEmpty(parsed.ErrorCode))
        {
            return AppResult<BarcodeLookupResultDto>.Ok(new BarcodeLookupResultDto(
                Found: false,
                CleanBarcode: parsed.CleanValue,
                Format: parsed.Format,
                IsScaleBarcode: false,
                Item: null,
                UnitName: string.Empty,
                UnitFactor: 1m,
                UnitPricePiasters: 0,
                SuggestedQuantity: 0,
                SuggestedLineTotalPiasters: 0,
                PriceIsAutoDerived: false,
                WarningAr: null,
                ErrorCode: parsed.ErrorCode,
                ErrorMessageAr: parsed.ErrorMessageAr));
        }

        var priceLists = await _db.PriceLists.AsNoTracking().ToListAsync(ct);
        var activePriceList = priceLists.FirstOrDefault(p => p.Id == priceListId)
            ?? priceLists.FirstOrDefault(p => p.IsDefault)
            ?? priceLists.First();

        Item? matchedItem = null;
        ItemBarcode? matchedBarcode = null;

        // 1. Direct barcode match (including UPC-A normalized with leading 0)
        matchedBarcode = await _db.ItemBarcodes
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Barcode == parsed.CleanValue || b.Barcode == parsed.RawValue.Trim(), ct);

        if (matchedBarcode is not null)
        {
            matchedItem = await _db.Items
                .AsNoTracking()
                .Include(i => i.Category)
                .Include(i => i.TaxRate)
                .Include(i => i.Barcodes)
                .Include(i => i.Units)
                .Include(i => i.Prices)
                .FirstOrDefaultAsync(i => i.Id == matchedBarcode.ItemId, ct);
        }
        else if (parsed.IsScaleBarcode || parsed.Format == "PLU")
        {
            // 2. Scale PLU lookup (try both primary and alternate PLU extraction)
            var candidates = new[] { parsed.PluCode, parsed.AlternatePluCode }
                .Where(x => !string.IsNullOrEmpty(x))
                .ToList();

            matchedItem = await _db.Items
                .AsNoTracking()
                .Include(i => i.Category)
                .Include(i => i.TaxRate)
                .Include(i => i.Barcodes)
                .Include(i => i.Units)
                .Include(i => i.Prices)
                .FirstOrDefaultAsync(i => i.PluCode != null && candidates.Contains(i.PluCode), ct);
        }

        if (matchedItem is null)
        {
            return AppResult<BarcodeLookupResultDto>.Ok(new BarcodeLookupResultDto(
                Found: false,
                CleanBarcode: parsed.CleanValue,
                Format: parsed.Format,
                IsScaleBarcode: parsed.IsScaleBarcode,
                Item: null,
                UnitName: string.Empty,
                UnitFactor: 1m,
                UnitPricePiasters: 0,
                SuggestedQuantity: 1m,
                SuggestedLineTotalPiasters: 0,
                PriceIsAutoDerived: false,
                WarningAr: null,
                ErrorCode: "ITEM_NOT_FOUND",
                ErrorMessageAr: "الباركود غير مسجل — أضفه كصنف جديد"));
        }

        var stock = await _db.StockLevels
            .AsNoTracking()
            .Where(s => s.BranchId == _tenant.BranchId && s.ItemId == matchedItem.Id)
            .Select(s => s.Quantity)
            .FirstOrDefaultAsync(ct);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var isExpired = await _db.ItemBatches
            .AsNoTracking()
            .AnyAsync(b => b.BranchId == _tenant.BranchId && b.ItemId == matchedItem.Id && b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate < today, ct);

        var dto = MapItem(matchedItem, priceLists, stock, isExpired);

        if (!matchedItem.IsActive)
        {
            return AppResult<BarcodeLookupResultDto>.Ok(new BarcodeLookupResultDto(
                false, parsed.CleanValue, parsed.Format, parsed.IsScaleBarcode, dto,
                matchedItem.BaseUnit, 1m, 0, 0, 0, false, null,
                "ITEM_INACTIVE", "الصنف موقوف حاليًا ولا يمكن بيعه"));
        }

        if (isExpired)
        {
            return AppResult<BarcodeLookupResultDto>.Ok(new BarcodeLookupResultDto(
                false, parsed.CleanValue, parsed.Format, parsed.IsScaleBarcode, dto,
                matchedItem.BaseUnit, 1m, 0, 0, 0, false, null,
                "ITEM_EXPIRED", "الصنف منتهي الصلاحية ومحجوز عن البيع"));
        }

        var (baseUnitPrice, isAutoDerived) = PickPrice(dto.Prices, activePriceList.Kind);
        var unitFactor = matchedBarcode?.UnitFactor ?? 1m;
        var unitName = matchedBarcode?.UnitName ?? matchedItem.BaseUnit;

        decimal suggestedQty = 1m;
        long unitPrice = (long)Math.Round(baseUnitPrice * unitFactor, MidpointRounding.AwayFromZero);
        long lineTotal = unitPrice;
        string? warning = null;

        if (parsed.IsScaleBarcode && parsed.EmbeddedValue.HasValue)
        {
            var scaleCalc = BarcodeEngine.CalculateScaleSale(
                parsed.EmbeddedValue.Value,
                baseUnitPrice,
                parsed.ScaleModeUsed ?? ScaleMode.Weight);

            suggestedQty = scaleCalc.QuantityKg;
            lineTotal = scaleCalc.LineTotalPiasters;
            unitPrice = baseUnitPrice;
            warning = scaleCalc.WarningAr;
        }

        return AppResult<BarcodeLookupResultDto>.Ok(new BarcodeLookupResultDto(
            Found: true,
            CleanBarcode: parsed.CleanValue,
            Format: parsed.Format,
            IsScaleBarcode: parsed.IsScaleBarcode,
            Item: dto,
            UnitName: unitName,
            UnitFactor: unitFactor,
            UnitPricePiasters: unitPrice,
            SuggestedQuantity: suggestedQty,
            SuggestedLineTotalPiasters: lineTotal,
            PriceIsAutoDerived: isAutoDerived,
            WarningAr: warning,
            ErrorCode: null,
            ErrorMessageAr: null));
    }

    public async Task<AppResult<ItemDto>> CreateItemAsync(CreateItemRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.NameAr))
            return AppResult<ItemDto>.Fail("ITEM_NAME_REQUIRED", "اسم الصنف العربي إجباري", 400);
        if (req.RetailPricePiasters <= 0)
            return AppResult<ItemDto>.Fail("ITEM_PRICE_INVALID", "سعر البيع القطاعي لازم يكون أكبر من صفر", 400);

        var cleanBarcode = BarcodeEngine.Clean(req.Barcode);
        if (!string.IsNullOrEmpty(cleanBarcode))
        {
            var parsed = BarcodeEngine.Parse(cleanBarcode);
            if (!string.IsNullOrEmpty(parsed.ErrorCode))
                return AppResult<ItemDto>.Fail(parsed.ErrorCode, parsed.ErrorMessageAr ?? "باركود غير صالح", 400);

            cleanBarcode = parsed.CleanValue;
            var existing = await _db.ItemBarcodes
                .Include(b => b.Item)
                .FirstOrDefaultAsync(b => b.Barcode == cleanBarcode, ct);
            if (existing is not null)
            {
                return AppResult<ItemDto>.Fail(
                    "ITEM_BARCODE_DUPLICATE",
                    "الباركود ده مستخدم في صنف تاني",
                    409,
                    $"الباركود {cleanBarcode} مسجل على صنف: {existing.Item?.NameAr}");
            }
        }

        var taxRate = await _db.TaxRates.FirstOrDefaultAsync(t => t.Rate == req.TaxRatePercent, ct)
            ?? await _db.TaxRates.FirstOrDefaultAsync(ct);

        var code = string.IsNullOrWhiteSpace(req.Code)
            ? $"IT-{Random.Shared.Next(10000, 99999)}"
            : req.Code.Trim();

        var item = new Item
        {
            Code = code,
            NameAr = req.NameAr.Trim(),
            NameEn = string.IsNullOrWhiteSpace(req.NameEn) ? null : req.NameEn.Trim(),
            SearchText = ArabicNormalizer.NormalizeForSearch($"{code} {req.NameAr} {req.NameEn} {cleanBarcode} {req.PluCode}"),
            CategoryId = req.CategoryId,
            BaseUnit = string.IsNullOrWhiteSpace(req.BaseUnit) ? "قطعة" : req.BaseUnit.Trim(),
            IsWeighed = req.IsWeighed,
            RequiresBatch = req.RequiresBatch,
            ShelfLifeDays = req.ShelfLifeDays,
            ReorderLevel = Math.Max(0, req.ReorderLevel),
            LastCostPiasters = Math.Max(0, req.LastCostPiasters),
            TaxRateId = taxRate?.Id ?? RafeaConstants.DefaultVatTaxRateId,
            PluCode = string.IsNullOrWhiteSpace(req.PluCode) ? null : BarcodeEngine.Clean(req.PluCode),
            IsActive = true,
            IsFavorite = req.IsFavorite
        };

        _db.Items.Add(item);
        _db.ItemUnits.Add(new ItemUnit
        {
            ItemId = item.Id,
            UnitName = item.BaseUnit,
            Factor = 1m,
            IsDefaultSale = true
        });

        _db.ItemPrices.Add(new ItemPrice
        {
            ItemId = item.Id,
            PriceListId = RafeaConstants.RetailPriceListId,
            PricePiasters = req.RetailPricePiasters
        });

        if (req.HalfWholesalePricePiasters is > 0)
        {
            _db.ItemPrices.Add(new ItemPrice
            {
                ItemId = item.Id,
                PriceListId = RafeaConstants.HalfWholesalePriceListId,
                PricePiasters = req.HalfWholesalePricePiasters.Value
            });
        }

        if (req.WholesalePricePiasters is > 0)
        {
            _db.ItemPrices.Add(new ItemPrice
            {
                ItemId = item.Id,
                PriceListId = RafeaConstants.WholesalePriceListId,
                PricePiasters = req.WholesalePricePiasters.Value
            });
        }

        if (!string.IsNullOrEmpty(cleanBarcode))
        {
            Enum.TryParse<BarcodeType>(req.BarcodeType, true, out var bType);
            _db.ItemBarcodes.Add(new ItemBarcode
            {
                ItemId = item.Id,
                Barcode = cleanBarcode,
                Type = bType,
                UnitFactor = 1m,
                UnitName = item.BaseUnit
            });
        }

        var openingQty = Math.Max(0, req.OpeningStock);
        _db.StockLevels.Add(new StockLevel
        {
            BranchId = _tenant.BranchId,
            ItemId = item.Id,
            Quantity = openingQty,
            AvgCostPiasters = item.LastCostPiasters
        });
        if (openingQty > 0)
        {
            _db.StockMovements.Add(new StockMovement
            {
                BranchId = _tenant.BranchId,
                ItemId = item.Id,
                Type = StockMovementType.Opening,
                QuantityDelta = openingQty,
                QuantityBefore = 0,
                QuantityAfter = openingQty,
                UnitCostPiasters = item.LastCostPiasters,
                ReferenceType = "ItemCreate",
                ReferenceId = item.Id,
                Note = "رصيد افتتاحي عند إنشاء الصنف",
                UserId = _tenant.UserId
            });
        }

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            DeviceId = _tenant.DeviceId,
            Action = "items.create",
            Entity = nameof(Item),
            EntityId = item.Id,
            AfterJson = JsonSerializer.Serialize(new { item.Code, item.NameAr, req.RetailPricePiasters, cleanBarcode })
        });

        await _db.SaveChangesAsync(ct);
        var dto = await GetItemByIdAsync(item.Id, ct);
        return AppResult<ItemDto>.Ok(dto!);
    }

    public async Task<AppResult<ItemDto>> UpdateItemAsync(Guid id, UpdateItemRequest req, CancellationToken ct = default)
    {
        var item = await _db.Items
            .Include(i => i.Prices)
            .Include(i => i.Barcodes)
            .FirstOrDefaultAsync(i => i.Id == id, ct);

        if (item is null)
            return AppResult<ItemDto>.Fail("ITEM_NOT_FOUND", "الصنف غير موجود", 404);

        if (string.IsNullOrWhiteSpace(req.NameAr))
            return AppResult<ItemDto>.Fail("ITEM_NAME_REQUIRED", "اسم الصنف العربي إجباري", 400);

        if (req.RetailPricePiasters <= 0)
            return AppResult<ItemDto>.Fail("ITEM_PRICE_INVALID", "سعر البيع لازم يكون أكبر من صفر", 400);

        var before = JsonSerializer.Serialize(new { item.NameAr, item.IsActive });

        item.NameAr = req.NameAr.Trim();
        item.NameEn = string.IsNullOrWhiteSpace(req.NameEn) ? null : req.NameEn.Trim();
        item.CategoryId = req.CategoryId;
        item.BaseUnit = string.IsNullOrWhiteSpace(req.BaseUnit) ? item.BaseUnit : req.BaseUnit.Trim();
        item.IsWeighed = req.IsWeighed;
        item.RequiresBatch = req.RequiresBatch;
        item.ShelfLifeDays = req.ShelfLifeDays;
        item.ReorderLevel = Math.Max(0, req.ReorderLevel);
        item.LastCostPiasters = Math.Max(0, req.LastCostPiasters);
        item.IsActive = req.IsActive;
        item.IsFavorite = req.IsFavorite;

        var barcodeText = string.Join(' ', item.Barcodes.Select(b => b.Barcode));
        item.SearchText = ArabicNormalizer.NormalizeForSearch($"{item.Code} {item.NameAr} {item.NameEn} {barcodeText} {item.PluCode}");

        UpsertPrice(item, RafeaConstants.RetailPriceListId, req.RetailPricePiasters);
        if (req.HalfWholesalePricePiasters is > 0)
            UpsertPrice(item, RafeaConstants.HalfWholesalePriceListId, req.HalfWholesalePricePiasters.Value);
        else
            RemovePrice(item, RafeaConstants.HalfWholesalePriceListId);

        if (req.WholesalePricePiasters is > 0)
            UpsertPrice(item, RafeaConstants.WholesalePriceListId, req.WholesalePricePiasters.Value);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            DeviceId = _tenant.DeviceId,
            Action = "items.edit",
            Entity = nameof(Item),
            EntityId = item.Id,
            BeforeJson = before,
            AfterJson = JsonSerializer.Serialize(new { item.NameAr, req.RetailPricePiasters, req.IsActive })
        });

        await _db.SaveChangesAsync(ct);
        var dto = await GetItemByIdAsync(item.Id, ct);
        return AppResult<ItemDto>.Ok(dto!);
    }

    public async Task<AppResult<ItemDto>> UpdateItemPriceAsync(Guid id, UpdateItemPriceRequest req, CancellationToken ct = default)
    {
        var item = await _db.Items.Include(i => i.Prices).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
            return AppResult<ItemDto>.Fail("ITEM_NOT_FOUND", "الصنف غير موجود", 404);
        if (req.RetailPricePiasters <= 0)
            return AppResult<ItemDto>.Fail("ITEM_PRICE_INVALID", "السعر لازم يكون أكبر من صفر", 400);

        var before = JsonSerializer.Serialize(item.Prices.Select(p => new { p.PriceListId, p.PricePiasters }));
        UpsertPrice(item, RafeaConstants.RetailPriceListId, req.RetailPricePiasters);
        if (req.HalfWholesalePricePiasters is > 0)
            UpsertPrice(item, RafeaConstants.HalfWholesalePriceListId, req.HalfWholesalePricePiasters.Value);
        else
            RemovePrice(item, RafeaConstants.HalfWholesalePriceListId);
        if (req.WholesalePricePiasters is > 0)
            UpsertPrice(item, RafeaConstants.WholesalePriceListId, req.WholesalePricePiasters.Value);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = _tenant.UserId,
            DeviceId = _tenant.DeviceId,
            Action = "items.edit_price",
            Entity = nameof(Item),
            EntityId = item.Id,
            BeforeJson = before,
            AfterJson = JsonSerializer.Serialize(req)
        });

        await _db.SaveChangesAsync(ct);
        return AppResult<ItemDto>.Ok((await GetItemByIdAsync(item.Id, ct))!);
    }

    public async Task<AppResult<ItemDto>> AddBarcodeAsync(Guid itemId, AddBarcodeRequest req, CancellationToken ct = default)
    {
        var item = await _db.Items.Include(i => i.Barcodes).FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null)
            return AppResult<ItemDto>.Fail("ITEM_NOT_FOUND", "الصنف غير موجود", 404);

        var parsed = BarcodeEngine.Parse(req.Barcode);
        if (!string.IsNullOrEmpty(parsed.ErrorCode))
            return AppResult<ItemDto>.Fail(parsed.ErrorCode, parsed.ErrorMessageAr ?? "باركود غير صالح", 400);

        var existing = await _db.ItemBarcodes.Include(b => b.Item)
            .FirstOrDefaultAsync(b => b.Barcode == parsed.CleanValue, ct);
        if (existing is not null)
        {
            return AppResult<ItemDto>.Fail(
                "ITEM_BARCODE_DUPLICATE",
                "الباركود ده مستخدم في صنف تاني",
                409,
                $"مسجل على صنف: {existing.Item?.NameAr}");
        }

        Enum.TryParse<BarcodeType>(req.Type, true, out var bType);
        _db.ItemBarcodes.Add(new ItemBarcode
        {
            ItemId = item.Id,
            Barcode = parsed.CleanValue,
            Type = bType,
            UnitFactor = req.UnitFactor > 0 ? req.UnitFactor : 1m,
            UnitName = string.IsNullOrWhiteSpace(req.UnitName) ? item.BaseUnit : req.UnitName.Trim()
        });

        item.SearchText = $"{item.SearchText} {parsed.CleanValue}";
        await _db.SaveChangesAsync(ct);
        return AppResult<ItemDto>.Ok((await GetItemByIdAsync(item.Id, ct))!);
    }

    public async Task<CatalogSyncDto> GetCatalogSyncAsync(DateTimeOffset? since = null, CancellationToken ct = default)
    {
        var cats = await GetCategoriesAsync(ct);
        var lists = await GetPriceListsAsync(ct);
        var allItems = await GetItemsAsync(page: 1, pageSize: 200, ct: ct);
        var filtered = since.HasValue
            ? allItems.Items.Where(i => i.UpdatedAt > since.Value).ToList()
            : allItems.Items;

        var now = DateTimeOffset.UtcNow;
        return new CatalogSyncDto(now.ToUnixTimeMilliseconds().ToString(), now, cats, lists, filtered);
    }

    private void UpsertPrice(Item item, Guid priceListId, long pricePiasters)
    {
        var existing = item.Prices.FirstOrDefault(p => p.PriceListId == priceListId);
        if (existing is not null)
        {
            existing.PricePiasters = pricePiasters;
        }
        else
        {
            var np = new ItemPrice
            {
                ItemId = item.Id,
                PriceListId = priceListId,
                PricePiasters = pricePiasters
            };
            item.Prices.Add(np);
            _db.ItemPrices.Add(np);
        }
    }

    private void RemovePrice(Item item, Guid priceListId)
    {
        var existing = item.Prices.FirstOrDefault(p => p.PriceListId == priceListId);
        if (existing is not null)
        {
            item.Prices.Remove(existing);
            _db.ItemPrices.Remove(existing);
        }
    }

    private static (long PricePiasters, bool IsAutoDerived) PickPrice(ItemPriceSummaryDto prices, PriceListKind kind) =>
        kind switch
        {
            PriceListKind.HalfWholesale => (prices.HalfWholesalePiasters, prices.HalfWholesaleIsAutoDerived),
            PriceListKind.Wholesale => (prices.WholesalePiasters, false),
            _ => (prices.RetailPiasters, false)
        };

    private static ItemDto MapItem(Item i, List<PriceList> priceLists, decimal stockQty, bool isExpired)
    {
        var retailId = priceLists.FirstOrDefault(p => p.Kind == PriceListKind.Retail)?.Id ?? RafeaConstants.RetailPriceListId;
        var halfId = priceLists.FirstOrDefault(p => p.Kind == PriceListKind.HalfWholesale)?.Id ?? RafeaConstants.HalfWholesalePriceListId;
        var wsId = priceLists.FirstOrDefault(p => p.Kind == PriceListKind.Wholesale)?.Id ?? RafeaConstants.WholesalePriceListId;

        var retailPrice = i.Prices.FirstOrDefault(p => p.PriceListId == retailId)?.PricePiasters ?? 0;
        var explicitHalf = i.Prices.FirstOrDefault(p => p.PriceListId == halfId)?.PricePiasters;
        var wsPrice = i.Prices.FirstOrDefault(p => p.PriceListId == wsId)?.PricePiasters ?? retailPrice;

        var (halfPrice, halfAuto) = MoneyHelper.ResolveHalfWholesale(retailPrice, explicitHalf, wsPrice);

        return new ItemDto(
            i.Id,
            i.Code,
            i.NameAr,
            i.NameEn,
            i.CategoryId,
            i.Category?.NameAr ?? "عام",
            i.BaseUnit,
            i.IsWeighed,
            i.RequiresBatch,
            i.IsReturnable,
            i.ShelfLifeDays,
            i.ReorderLevel,
            i.LastCostPiasters,
            i.TaxRate?.Rate ?? 14m,
            i.PluCode,
            i.ImageUrl,
            i.IsActive,
            i.IsFavorite,
            stockQty,
            isExpired,
            new ItemPriceSummaryDto(retailPrice, halfPrice, halfAuto, wsPrice),
            i.Barcodes.Select(b => new ItemBarcodeDto(b.Id, b.Barcode, b.Type.ToString(), b.UnitFactor, b.UnitName)).ToList(),
            i.Units.Select(u => new ItemUnitDto(u.Id, u.UnitName, u.Factor, u.IsDefaultSale)).ToList(),
            i.UpdatedAt);
    }
}
