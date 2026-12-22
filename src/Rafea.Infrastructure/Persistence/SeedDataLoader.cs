using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Domain.Common;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Shared.Barcode;
using Rafea.Shared.Money;
using Rafea.Shared.Text;

namespace Rafea.Infrastructure.Persistence;

public static class SeedDataLoader
{
    public static async Task EnsureSeededAsync(
        RafeaDbContext db,
        string? seedDirectory = null,
        bool includeDemoUsers = true,
        string? bootstrapOwnerPhone = null,
        string? bootstrapOwnerPassword = null,
        string? bootstrapOwnerPin = null,
        string? bootstrapOwnerName = null)
    {
        await db.Database.EnsureCreatedAsync();

        // Validate that the current schema is present. Never delete a database automatically:
        // a missing table/column must stop startup, not destroy production data.
        try
        {
            _ = await db.Users.AnyAsync();
            _ = await db.DenominationSettings.AnyAsync();
            _ = await db.OnlineOrders.AnyAsync();
            _ = await db.OrderStatusHistories.AnyAsync();
            _ = await db.StoreSettings.Select(s => s.GroupName).FirstOrDefaultAsync();
            _ = await db.OnlineOrders.Select(o => o.PaymentProofPath).FirstOrDefaultAsync();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Database schema is missing required tables or columns. The database was not modified or deleted. Apply the required EF Core migration/upgrade before starting this version.",
                ex);
        }

        if (await db.Tenants.AnyAsync())
        {
            await SyncRolesAndPermissionsAsync(db, RafeaConstants.DemoTenantId, includeDemoUsers);
            if (includeDemoUsers)
            {
                var demoPhones = new[] { "01000000001", "01000000002", "01000000003", "01000000004", "01013818318" };
                var disabledDemos = await db.Users.Where(u => demoPhones.Contains(u.Phone) && !u.IsActive).ToListAsync();
                foreach (var du in disabledDemos)
                    du.IsActive = true;
            }
            if (!includeDemoUsers)
            {
                await DisableDemoAccountsAsync(db);
                var legacyDemoShift = await db.Shifts.FirstOrDefaultAsync(s =>
                    s.Id == RafeaConstants.DefaultShiftId && s.UserId == "أحمد (كاشير)");
                if (legacyDemoShift is not null && legacyDemoShift.Status == ShiftStatus.Open)
                {
                    legacyDemoShift.Status = ShiftStatus.Closed;
                    legacyDemoShift.ClosedAt = DateTimeOffset.UtcNow;
                    legacyDemoShift.Notes = string.Join(" | ", new[] { legacyDemoShift.Notes, "أُغلقت تلقائيًا عند تعطيل بيانات التجربة في بيئة الإنتاج" }.Where(x => !string.IsNullOrWhiteSpace(x)));
                }
                await EnsureBootstrapOwnerAsync(db, RafeaConstants.DemoTenantId, bootstrapOwnerPhone, bootstrapOwnerPassword, bootstrapOwnerPin, bootstrapOwnerName);
            }
            await EnsureExtendedSettingsAsync(db, RafeaConstants.DemoTenantId);
            await db.SaveChangesAsync();
            if (!includeDemoUsers && !await HasActiveOwnerAsync(db))
                throw new InvalidOperationException("No active owner exists. Configure Bootstrap__OwnerPhone, Bootstrap__OwnerPassword (12+ chars), and Bootstrap__OwnerPin (4+ chars) once to create the first production owner.");
            return;
        }

        var tenantId = RafeaConstants.DemoTenantId;
        var branchId = RafeaConstants.MainBranchId;
        var deviceId = RafeaConstants.DefaultDeviceId;

        db.Tenants.Add(new Tenant
        {
            Id = tenantId,
            TenantId = tenantId,
            Name = "سوبر ماركت الرافع",
            Slug = "rafea",
            Phone = "01013818318",
            TaxNumber = "123-456-789",
            Currency = "EGP"
        });

        db.Branches.Add(new Branch
        {
            Id = branchId,
            TenantId = tenantId,
            Name = "الفرع الرئيسي",
            Address = "القاهرة — مدينة نصر",
            Phone = "01013818318",
            IsActive = true
        });

        db.Devices.Add(new Device
        {
            Id = deviceId,
            TenantId = tenantId,
            BranchId = branchId,
            Name = "كاشير 1",
            DeviceKey = "POS-01",
            LastSeenAt = DateTimeOffset.UtcNow
        });

        var vat14 = new TaxRate
        {
            Id = RafeaConstants.DefaultVatTaxRateId,
            TenantId = tenantId,
            Name = "ضريبة القيمة المضافة 14%",
            Rate = 14m,
            IsIncludedInPrice = true
        };
        var vat0 = new TaxRate
        {
            Id = RafeaConstants.ZeroVatTaxRateId,
            TenantId = tenantId,
            Name = "معفى من الضريبة",
            Rate = 0m,
            IsIncludedInPrice = true
        };
        db.TaxRates.AddRange(vat14, vat0);

        var retail = new PriceList
        {
            Id = RafeaConstants.RetailPriceListId,
            TenantId = tenantId,
            Name = "قطاعي",
            Kind = PriceListKind.Retail,
            IsDefault = true
        };
        var half = new PriceList
        {
            Id = RafeaConstants.HalfWholesalePriceListId,
            TenantId = tenantId,
            Name = "نص جملة",
            Kind = PriceListKind.HalfWholesale,
            IsAutoDerived = true
        };
        var wholesale = new PriceList
        {
            Id = RafeaConstants.WholesalePriceListId,
            TenantId = tenantId,
            Name = "جملة",
            Kind = PriceListKind.Wholesale
        };
        db.PriceLists.AddRange(retail, half, wholesale);

        SeedAuthAndFloat(db, tenantId, branchId, includeDemoUsers);
        if (!includeDemoUsers)
            await EnsureBootstrapOwnerAsync(db, tenantId, bootstrapOwnerPhone, bootstrapOwnerPassword, bootstrapOwnerPin, bootstrapOwnerName);

        if (includeDemoUsers)
        {
            db.Shifts.Add(new Shift
            {
                Id = RafeaConstants.DefaultShiftId,
                TenantId = tenantId,
                BranchId = branchId,
                DeviceId = deviceId,
                UserId = "أحمد (كاشير)",
                ShiftNumber = 1,
                OpeningCashPiasters = 150000, // 1500.00 ج.م (بيانات تجربة فقط)
                ExpectedCashPiasters = 150000,
                Status = ShiftStatus.Open,
                Notes = "وردية تجريبية مفتوحة"
            });
        }

        // Locate seed folder (from uploaded rafea-seed-a3ecc7ee.zip)
        var resolvedDir = ResolveSeedDirectory(seedDirectory);
        if (resolvedDir is not null)
        {
            await SeedFromCsvAsync(db, resolvedDir, tenantId, branchId, vat14.Id, retail.Id, half.Id, wholesale.Id);
        }
        else
        {
            SeedFallbackItems(db, tenantId, branchId, vat14.Id, retail.Id, half.Id, wholesale.Id);
        }

        await EnsureExtendedSettingsAsync(db, tenantId);
        await db.SaveChangesAsync();
        if (!includeDemoUsers && !await HasActiveOwnerAsync(db))
            throw new InvalidOperationException("No active owner exists. Configure Bootstrap__OwnerPhone, Bootstrap__OwnerPassword (12+ chars), and Bootstrap__OwnerPin (4+ chars) once to create the first production owner.");
    }

    private static async Task<bool> HasActiveOwnerAsync(RafeaDbContext db)
    {
        return await db.UserRoles.AnyAsync(ur =>
            ur.User != null && ur.User.IsActive && ur.Role != null && ur.Role.Name == "Owner");
    }

    private static async Task DisableDemoAccountsAsync(RafeaDbContext db)
    {
        var demoAccounts = await db.Users
            .Where(u =>
                (u.Phone == "01000000001" && u.Name == "الحاج محمد (المالك)") ||
                (u.Phone == "01000000002" && u.Name == "كريم (مدير فرع)") ||
                (u.Phone == "01000000003" && u.Name == "محمد (طيار)") ||
                (u.Phone == "01000000004" && u.Name == "علي (كاشير وطيار)") ||
                (u.Phone == "01013818318" && u.Name == "أحمد (كاشير)"))
            .ToListAsync();

        foreach (var user in demoAccounts)
        {
            user.IsActive = false;
            var refreshTokens = await db.RefreshTokens.Where(t => t.UserId == user.Id && !t.IsRevoked).ToListAsync();
            foreach (var refreshToken in refreshTokens)
                refreshToken.IsRevoked = true;
        }
    }

    private static async Task EnsureBootstrapOwnerAsync(
        RafeaDbContext db,
        Guid tenantId,
        string? phoneInput,
        string? password,
        string? pin,
        string? name)
    {
        if (await HasActiveOwnerAsync(db))
            return;

        var phone = new string((phoneInput ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (phone.Length != 11 || !phone.StartsWith("01", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 256 ||
            string.IsNullOrWhiteSpace(pin) || pin.Length is < 4 or > 128)
            throw new InvalidOperationException("First production setup requires Bootstrap__OwnerPhone (Egyptian 11-digit mobile), Bootstrap__OwnerPassword (12+ chars), and Bootstrap__OwnerPin (4+ chars).");

        var existingUser = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone);
        if (existingUser is not null)
            throw new InvalidOperationException("Bootstrap__OwnerPhone already belongs to a non-owner account. Choose a different phone or assign the Owner role manually.");

        var ownerRole = db.Roles.Local.FirstOrDefault(r => r.Name == "Owner")
            ?? await db.Roles.FirstOrDefaultAsync(r => r.Name == "Owner");
        if (ownerRole is null)
            throw new InvalidOperationException("Owner role is missing; cannot bootstrap the production owner.");

        var owner = new User
        {
            TenantId = tenantId,
            Name = string.IsNullOrWhiteSpace(name) ? "مالك النظام" : name.Trim(),
            Phone = phone,
            PasswordHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret(password),
            PinHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret(pin),
            IsActive = true
        };
        db.Users.Add(owner);
        db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = owner.Id, RoleId = ownerRole.Id });
    }

    private static async Task EnsureExtendedSettingsAsync(RafeaDbContext db, Guid tenantId)
    {
        var existingKeys = (await db.StoreSettings.Select(s => s.Key).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var defaults = new (string Key, string Value, string Type, string Group, string LabelAr, bool Secret)[]
        {
            ("brand.logo", "", "file", "brand", "شعار المحل (اللوجو)", false),
            ("brand.primary", "#9096F8", "string", "brand", "اللون الأساسي", false),
            ("brand.primaryDark", "#4B52C9", "string", "brand", "اللون الأساسي للنص", false),
            ("brand.accent", "#9096F8", "string", "brand", "لون التمييز", false),
            ("brand.bg", "#F7F7FB", "string", "brand", "لون الخلفية", false),
            ("brand.surface", "#FFFFFF", "string", "brand", "لون الكروت", false),
            ("brand.text", "#0E101A", "string", "brand", "لون النص الأساسي", false),
            ("brand.success", "#1F9D55", "string", "brand", "لون النجاح", false),
            ("brand.danger", "#C62828", "string", "brand", "لون الخطر", false),
            ("brand.theme", "light", "string", "brand", "الوضع الافتراضي", false),
            ("brand.font", "IBM Plex Sans Arabic", "string", "brand", "الخط", false),
            ("store.name", "سوبر ماركت الرافع", "string", "store", "الاسم التجاري", false),
            ("store.legalName", "سوبر ماركت الرافع للتجارة", "string", "store", "الاسم القانوني", false),
            ("store.cr", "", "string", "store", "السجل التجاري", false),
            ("store.taxId", "123-456-789", "string", "store", "الرقم الضريبي", false),
            ("store.address", "القاهرة — مدينة نصر", "string", "store", "العنوان والفرع", false),
            ("store.phone", "01013818318", "string", "store", "رقم الهاتف", false),
            ("pay.transferNumber", "01013818318", "string", "pay", "رقم التحويل / المحفظة", false),
            ("tax.rate", "14", "decimal", "pay", "نسبة الضريبة %", false),
            ("tax.inclusive", "true", "bool", "pay", "الأسعار شاملة الضريبة", false),
            ("receipt.header", "أهلاً بكم في سوبر ماركت الرافع", "string", "receipt", "ترويسة الفاتورة", false),
            ("receipt.footer", "شكرًا لزيارتكم — الاستبدال خلال 14 يومًا بالفاتورة", "string", "receipt", "تذييل الفاتورة", false),
            ("receipt.paper", "80mm", "string", "receipt", "مقاس ورق الطباعة", false),
            ("receipt.copies", "1", "int", "receipt", "عدد نسخ الفاتورة", false),
            ("receipt.qr", "true", "bool", "receipt", "إظهار QR في الفاتورة", false),
            ("invoice.prefix", "R-01-", "string", "receipt", "بادئة رقم الفاتورة", false),
            ("eta.enabled", "false", "bool", "receipt", "تفعيل الفاتورة الإلكترونية ETA", false),
            ("web.enabled", "true", "bool", "web", "تفعيل المتجر الأونلاين", false),
            ("web.deliveryFee", "20", "decimal", "web", "رسوم التوصيل (ج.م)", false),
            ("web.minOrder", "50", "decimal", "web", "الحد الأدنى للطلب (ج.م)", false),
            ("web.paused", "false", "bool", "web", "إيقاف الطلبات مؤقتًا", false),
            ("web.pauseMessage", "", "string", "web", "رسالة الإيقاف المؤقت", false),
            ("web.template", "premium-grid", "string", "web", "قالب المتجر", false),
            ("web.heroTitle", "كل احتياجات بيتك في مكان واحد", "string", "web", "عنوان واجهة المتجر", false),
            ("web.heroSubtitle", "اطلب بسهولة واستلم من الفرع أو لباب البيت", "string", "web", "وصف واجهة المتجر", false),
            ("web.accentColor", "#0D9488", "string", "web", "لون المتجر الأساسي", false),
            ("web.showCategories", "true", "bool", "web", "إظهار أقسام المنتجات", false),
            ("web.showOffers", "true", "bool", "web", "إظهار رابط العروض", false),
            ("web.showTrackOrder", "true", "bool", "web", "إظهار تتبع الطلب", false),
            ("web.showLogin", "true", "bool", "web", "إظهار تسجيل الدخول", false),
            ("wa.enabled", "false", "bool", "wa", "تفعيل إرسال واتساب", false),
            ("wa.provider", "meta_cloud", "string", "wa", "مزوّد واتساب", false),
            ("wa.phoneNumberId", "", "string", "wa", "Phone Number ID", false),
            ("wa.token", "", "string", "wa", "Access Token", true),
            ("wa.template", "invoice_utility", "string", "wa", "اسم القالب", false),
            ("wa.lang", "ar", "string", "wa", "لغة القالب", false),
            ("wa.dailyLimit", "500", "int", "wa", "الحد اليومي للرسائل", false),
            ("rules.cashierMaxDiscount", "10", "int", "rules", "حد الخصم للكاشير %", false),
            ("rules.cashierCanVoid", "false", "bool", "rules", "السماح للكاشير بالإلغاء", false),
            ("rules.requireShift", "true", "bool", "rules", "إلزام فتح وردية قبل البيع", false),
            ("rules.defaultFloat", "1500", "decimal", "rules", "العهدة الافتراضية (ج.م)", false),
            ("rules.lowStock", "5", "int", "rules", "حد التنبيه للمخزون", false),
            ("system.backupAt", "03:00", "string", "system", "موعد النسخة الاحتياطية اليومية", false),
            ("system.lang", "ar", "string", "system", "اللغة", false),
            ("system.dir", "rtl", "string", "system", "الاتجاه", false)
        };

        foreach (var d in defaults)
        {
            if (existingKeys.Contains(d.Key)) continue;
            db.StoreSettings.Add(new StoreSetting
            {
                TenantId = tenantId,
                Key = d.Key,
                ValueJson = d.Value,
                ValueType = d.Type,
                GroupName = d.Group,
                LabelAr = d.LabelAr,
                IsSecret = d.Secret,
                UpdatedBy = "seed"
            });
        }
    }

    private static async Task SyncRolesAndPermissionsAsync(RafeaDbContext db, Guid tenantId, bool includeDemoUsers)
    {
        var permDefs = GetPermissionDefs();
        var existingPerms = await db.Permissions.ToDictionaryAsync(p => p.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, label, grp) in permDefs)
        {
            if (!existingPerms.ContainsKey(key))
            {
                var p = new Permission { TenantId = tenantId, Key = key, LabelAr = label, GroupAr = grp };
                db.Permissions.Add(p);
                existingPerms[key] = p;
            }
        }

        var existingRoles = await db.Roles.ToDictionaryAsync(r => r.Name, StringComparer.OrdinalIgnoreCase);
        if (!existingRoles.TryGetValue("Owner", out var ownerRole))
        {
            ownerRole = new Role { TenantId = tenantId, Name = "Owner", DisplayNameAr = "مالك", IsSystem = true, MaxDiscountPercent = 100 };
            db.Roles.Add(ownerRole);
            existingRoles["Owner"] = ownerRole;
        }
        if (!existingRoles.TryGetValue("Manager", out var managerRole))
        {
            managerRole = new Role { TenantId = tenantId, Name = "Manager", DisplayNameAr = "مدير", IsSystem = true, MaxDiscountPercent = 50 };
            db.Roles.Add(managerRole);
            existingRoles["Manager"] = managerRole;
        }
        if (!existingRoles.TryGetValue("Cashier", out var cashierRole))
        {
            cashierRole = new Role { TenantId = tenantId, Name = "Cashier", DisplayNameAr = "كاشير", IsSystem = true, MaxDiscountPercent = 10 };
            db.Roles.Add(cashierRole);
            existingRoles["Cashier"] = cashierRole;
        }
        if (!existingRoles.TryGetValue("Driver", out var driverRole))
        {
            driverRole = new Role { TenantId = tenantId, Name = "Driver", DisplayNameAr = "طيار", IsSystem = true, MaxDiscountPercent = 0 };
            db.Roles.Add(driverRole);
            existingRoles["Driver"] = driverRole;
        }

        var existingLinks = await db.RolePermissions.ToListAsync();
        var linkSet = existingLinks.Select(rp => (rp.RoleId, rp.PermissionId)).ToHashSet();

        void Grant(Role role, string permKey)
        {
            if (!existingPerms.TryGetValue(permKey, out var perm)) return;
            if (linkSet.Add((role.Id, perm.Id)))
                db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = role.Id, PermissionId = perm.Id });
        }

        foreach (var (key, _, _) in permDefs)
            Grant(ownerRole, key);

        foreach (var key in GetManagerPermKeys())
            Grant(managerRole, key);

        foreach (var key in GetCashierPermKeys())
            Grant(cashierRole, key);

        Grant(driverRole, Perm.Orders);

        if (includeDemoUsers)
        {
            // Ensure demo Manager user exists for RBAC testing
            if (!await db.Users.AnyAsync(u => u.Phone == "01000000002"))
            {
                var mgrHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret("1234");
                var mgrUser = new User
                {
                    TenantId = tenantId,
                    Name = "كريم (مدير فرع)",
                    Phone = "01000000002",
                    PasswordHash = mgrHash,
                    PinHash = mgrHash,
                    IsActive = true
                };
                db.Users.Add(mgrUser);
                db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = mgrUser.Id, RoleId = managerRole.Id });
            }

            // Ensure demo Driver (طيار) user exists
            if (!await db.Users.AnyAsync(u => u.Phone == "01000000003"))
            {
                var drvHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret("1234");
                var drvUser = new User
                {
                    TenantId = tenantId,
                    Name = "محمد (طيار)",
                    Phone = "01000000003",
                    PasswordHash = drvHash,
                    PinHash = drvHash,
                    IsActive = true
                };
                db.Users.Add(drvUser);
                db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = drvUser.Id, RoleId = driverRole.Id });
            }
            // Ensure demo Mixed (كاشير + طيار) user exists
            if (!await db.Users.AnyAsync(u => u.Phone == "01000000004"))
            {
                var mixHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret("1234");
                var mixUser = new User
                {
                    TenantId = tenantId,
                    Name = "علي (كاشير وطيار)",
                    Phone = "01000000004",
                    PasswordHash = mixHash,
                    PinHash = mixHash,
                    IsActive = true
                };
                db.Users.Add(mixUser);
                db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = mixUser.Id, RoleId = cashierRole.Id });
                db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = mixUser.Id, RoleId = driverRole.Id });
            }
        }

    }

    private static (string Key, string LabelAr, string GroupAr)[] GetPermissionDefs() => new[]
    {
        (Perm.SalesCreate, "البيع وإنشاء فاتورة", "المبيعات"),
        (Perm.SalesDiscount, "خصم على سطر أو فاتورة", "المبيعات"),
        (Perm.SalesPriceOverride, "تعديل سعر البيع يدويًا", "المبيعات"),
        (Perm.SalesVoid, "إلغاء فاتورة", "المبيعات"),
        (Perm.SalesViewAll, "عرض مبيعات كل الكاشيرين", "المبيعات"),
        (Perm.ReturnsCreate, "عمل مرتجع", "المرتجعات"),
        (Perm.ItemsView, "عرض الأصناف", "الأصناف"),
        (Perm.ItemsManage, "إدارة الأصناف والأسعار", "الأصناف"),
        (Perm.StockView, "عرض المخزون والحركات", "المخزون"),
        (Perm.StockAdjust, "تسوية مخزون وتالف", "المخزون"),
        (Perm.StockCount, "جرد واعتماد الفروق", "المخزون"),
        (Perm.Purchases, "أوامر الشراء والاستلام", "المشتريات"),
        (Perm.Suppliers, "عرض الموردين", "المشتريات"),
        (Perm.Reports, "تقارير المبيعات والعمليات", "التقارير"),
        (Perm.Profit, "تقارير الأرباح والتكلفة", "التقارير"),
        (Perm.Settings, "الإعدادات العامة والهوية", "الإدارة"),
        (Perm.Audit, "سجل التدقيق", "الإدارة"),
        (Perm.Customers, "عرض العملاء والآجل", "العملاء"),
        (Perm.Users, "إدارة المستخدمين والصلاحيات", "الإدارة"),
        (Perm.ShiftOpen, "فتح وردية", "الوردية"),
        (Perm.ShiftOpenShort, "فتح وردية بعهدة أقل من الحد الأدنى", "الوردية"),
        (Perm.ShiftClose, "قفل وردية", "الوردية"),
        (Perm.ShiftCloseOther, "إغلاق وردية مستخدم آخر", "الوردية"),
        (Perm.ShiftViewOwn, "عرض الوردية الحالية", "الوردية"),
        (Perm.ShiftViewAll, "عرض كل الورديات", "الوردية"),
        (Perm.ShiftFloat, "إضافة/سحب فكة في الدرج", "الوردية"),
        (Perm.Orders, "إدارة الطلبات الأونلاين", "الطلبات"),
        (Perm.OrdersVerify, "مراجعة وتأكيد تحويل طلب أونلاين", "الطلبات")
    };

    private static string[] GetManagerPermKeys() => new[]
    {
        Perm.SalesCreate, Perm.SalesDiscount, Perm.SalesPriceOverride, Perm.SalesVoid, Perm.SalesViewAll,
        Perm.ReturnsCreate,
        Perm.ItemsView, Perm.ItemsManage,
        Perm.StockView, Perm.StockAdjust, Perm.StockCount,
        Perm.Purchases, Perm.Suppliers,
        Perm.Reports, Perm.Audit, Perm.Customers,
        Perm.ShiftOpen, Perm.ShiftOpenShort, Perm.ShiftClose, Perm.ShiftCloseOther,
        Perm.ShiftViewOwn, Perm.ShiftViewAll, Perm.ShiftFloat,
        Perm.Orders, Perm.OrdersVerify
    };

    private static string[] GetCashierPermKeys() => new[]
    {
        Perm.SalesCreate, Perm.SalesDiscount, Perm.ItemsView,
        Perm.ShiftOpen, Perm.ShiftViewOwn,
        Perm.Orders, Perm.OrdersVerify
    };

    private static void SeedAuthAndFloat(RafeaDbContext db, Guid tenantId, Guid branchId, bool includeDemoUsers)
    {
        // 1. Permissions (single source of truth Perm constants)
        var permDefs = GetPermissionDefs();

        var perms = new Dictionary<string, Permission>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, label, grp) in permDefs)
        {
            var p = new Permission { TenantId = tenantId, Key = key, LabelAr = label, GroupAr = grp };
            perms[key] = p;
            db.Permissions.Add(p);
        }

        // 2. Roles
        var ownerRole = new Role { TenantId = tenantId, Name = "Owner", DisplayNameAr = "مالك", IsSystem = true, MaxDiscountPercent = 100 };
        var managerRole = new Role { TenantId = tenantId, Name = "Manager", DisplayNameAr = "مدير", IsSystem = true, MaxDiscountPercent = 50 };
        var cashierRole = new Role { TenantId = tenantId, Name = "Cashier", DisplayNameAr = "كاشير", IsSystem = true, MaxDiscountPercent = 10 };
        var driverRole = new Role { TenantId = tenantId, Name = "Driver", DisplayNameAr = "طيار", IsSystem = true, MaxDiscountPercent = 0 };
        db.Roles.AddRange(ownerRole, managerRole, cashierRole, driverRole);

        foreach (var p in perms.Values)
            db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = ownerRole.Id, PermissionId = p.Id });

        foreach (var k in GetManagerPermKeys())
            db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = managerRole.Id, PermissionId = perms[k].Id });

        foreach (var k in GetCashierPermKeys())
            db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = cashierRole.Id, PermissionId = perms[k].Id });
        if (perms.TryGetValue(Perm.Orders, out var ordersPerm))
            db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = driverRole.Id, PermissionId = ordersPerm.Id });

        if (includeDemoUsers)
        {
            // 3. Demo Users (Owner/Manager with PIN 1234, Cashier with pass 1234)
            var ownerHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret("1234");
            var managerHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret("1234");
            var cashierHash = Rafea.Infrastructure.Services.PasswordSecurity.HashSecret("1234");

            var ownerUser = new User
            {
                TenantId = tenantId,
                Name = "الحاج محمد (المالك)",
                Phone = "01000000001",
                PasswordHash = ownerHash,
                PinHash = ownerHash,
                IsActive = true
            };
            var managerUser = new User
            {
                TenantId = tenantId,
                Name = "كريم (مدير فرع)",
                Phone = "01000000002",
                PasswordHash = managerHash,
                PinHash = managerHash,
                IsActive = true
            };
            var cashierUser = new User
            {
                TenantId = tenantId,
                Name = "أحمد (كاشير)",
                Phone = "01013818318",
                PasswordHash = cashierHash,
                IsActive = true
            };
            db.Users.AddRange(ownerUser, managerUser, cashierUser);
            db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = ownerUser.Id, RoleId = ownerRole.Id });
            db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = managerUser.Id, RoleId = managerRole.Id });
            var driverUser = new User
            {
                TenantId = tenantId,
                Name = "محمد (طيار)",
                Phone = "01000000003",
                PasswordHash = cashierHash,
                PinHash = cashierHash,
                IsActive = true
            };
            db.Users.Add(driverUser);
            db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = cashierUser.Id, RoleId = cashierRole.Id });
            db.UserRoles.Add(new UserRole { TenantId = tenantId, UserId = driverUser.Id, RoleId = driverRole.Id });

        }

        // 4. Egyptian Denominations (Section 4ج exact table)
        var denoms = new (long Val, string Label, DenominationKind Kind, int Min, int Target, int Initial)[]
        {
            (20000, "200 ج.م", DenominationKind.Note, 2, 4, 2),
            (10000, "100 ج.م", DenominationKind.Note, 3, 6, 4),
            (5000,  "50 ج.م",  DenominationKind.Note, 4, 8, 6),
            (2000,  "20 ج.م",  DenominationKind.Note, 8, 15, 10),
            (1000,  "10 ج.م",  DenominationKind.Note, 15, 25, 15),
            (500,   "5 ج.م",   DenominationKind.Note, 10, 20, 12),
            (100,   "1 ج.م",   DenominationKind.Coin, 40, 60, 40),
            (50,    "50 قرش",  DenominationKind.Coin, 30, 50, 30),
            (25,    "25 قرش",  DenominationKind.Coin, 20, 40, 20),
        };

        foreach (var d in denoms)
        {
            db.DenominationSettings.Add(new DenominationSetting
            {
                TenantId = tenantId,
                BranchId = branchId,
                ValuePiasters = d.Val,
                LabelAr = d.Label,
                Kind = d.Kind,
                MinCount = d.Min,
                TargetCount = d.Target,
                IsActive = true
            });

            if (includeDemoUsers)
            {
                db.ShiftFloatLines.Add(new ShiftFloatLine
                {
                    TenantId = tenantId,
                    ShiftId = RafeaConstants.DefaultShiftId,
                    DenominationPiasters = d.Val,
                    OpeningCount = d.Initial,
                    ExpectedCount = d.Initial,
                    IsEstimated = false
                });
            }
        }

        // Delivery zones are retained as editable startup defaults; sample customers, suppliers and coupon are dev-only.
        db.DeliveryZones.AddRange(
            new DeliveryZone { TenantId = tenantId, Name = "مدينة نصر - المنطقة الأولى", FeePiasters = 2000, MinOrderPiasters = 10000, EtaText = "خلال 45 دقيقة" },
            new DeliveryZone { TenantId = tenantId, Name = "مصر الجديدة", FeePiasters = 3000, MinOrderPiasters = 15000, EtaText = "خلال 60 دقيقة" });

        if (includeDemoUsers)
        {
            db.Suppliers.AddRange(
                new Supplier { TenantId = tenantId, Name = "شركة النيل للتوريدات", Phone = "01020000001", WhatsApp = "01020000001", PaymentTermsDays = 15 },
                new Supplier { TenantId = tenantId, Name = "مزارع الدلتا للألبان", Phone = "01020000002", WhatsApp = "01020000002", PaymentTermsDays = 7 });

            db.Customers.AddRange(
                new Customer { TenantId = tenantId, Name = "عميل تجريبي - قطاعي", Phone = "01011112222", CreditLimitPiasters = 50000, Points = 25, PriceListId = RafeaConstants.RetailPriceListId },
                new Customer { TenantId = tenantId, Name = "كافيه النور (جملة)", Phone = "01033334444", CreditLimitPiasters = 500000, Points = 120, PriceListId = RafeaConstants.WholesalePriceListId });

            db.Coupons.Add(new Coupon
            {
                TenantId = tenantId,
                Code = "RAFEA10",
                DiscountKind = "Percent",
                Value = 10,
                MaxUses = 500
            });
        }
    }

    private static string? ResolveSeedDirectory(string? explicitDir)
    {
        var candidates = new[]
        {
            explicitDir,
            Path.Combine(AppContext.BaseDirectory, "seed", "rafea-seed"),
            Path.Combine(Directory.GetCurrentDirectory(), "seed", "rafea-seed"),
            Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "seed", "rafea-seed"),
            @"d:\cluade\super-market3\seed\rafea-seed"
        };

        return candidates.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p) && File.Exists(Path.Combine(p, "items.csv")));
    }

    private static async Task SeedFromCsvAsync(
        RafeaDbContext db,
        string dir,
        Guid tenantId,
        Guid branchId,
        Guid vat14Id,
        Guid retailId,
        Guid halfId,
        Guid wholesaleId)
    {
        var catLines = await File.ReadAllLinesAsync(Path.Combine(dir, "categories.csv"));
        var categoryMap = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
        int sortOrder = 1;
        foreach (var line in catLines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');
            var nameAr = cols[0].Trim();
            var nameEn = cols.Length > 1 ? cols[1].Trim() : null;
            var cat = new Category
            {
                TenantId = tenantId,
                NameAr = nameAr,
                NameEn = nameEn,
                SortOrder = sortOrder++
            };
            categoryMap[nameAr] = cat;
            db.Categories.Add(cat);
        }

        var itemLines = await File.ReadAllLinesAsync(Path.Combine(dir, "items.csv"));
        var usedBarcodes = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;

        foreach (var line in itemLines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');
            if (cols.Length < 13) continue;

            index++;
            var code = cols[0].Trim();
            var nameAr = cols[1].Trim();
            var nameEn = cols[2].Trim();
            var catName = cols[3].Trim();
            var unit = cols[4].Trim();

            decimal.TryParse(cols[5], NumberStyles.Any, CultureInfo.InvariantCulture, out var retailEgp);
            decimal.TryParse(cols[6], NumberStyles.Any, CultureInfo.InvariantCulture, out var halfEgp);
            decimal.TryParse(cols[7], NumberStyles.Any, CultureInfo.InvariantCulture, out var wsEgp);
            decimal.TryParse(cols[8], NumberStyles.Any, CultureInfo.InvariantCulture, out var costEgp);

            var barcode = BarcodeEngine.Clean(cols[9]);
            var plu = BarcodeEngine.Clean(cols[10]);
            var isWeighed = string.Equals(cols[11].Trim(), "true", StringComparison.OrdinalIgnoreCase);
            var image = cols[12].Trim();

            if (!categoryMap.TryGetValue(catName, out var category))
            {
                category = new Category { TenantId = tenantId, NameAr = catName, SortOrder = sortOrder++ };
                categoryMap[catName] = category;
                db.Categories.Add(category);
            }

            var isDairyOrMeat = catName is "ألبان" or "لحوم ودواجن" or "مجمدات";
            var item = new Item
            {
                TenantId = tenantId,
                Code = code,
                NameAr = nameAr,
                NameEn = string.IsNullOrWhiteSpace(nameEn) ? null : nameEn,
                SearchText = ArabicNormalizer.NormalizeForSearch($"{code} {nameAr} {nameEn} {catName} {barcode} {plu}"),
                CategoryId = category.Id,
                BaseUnit = string.IsNullOrWhiteSpace(unit) ? "قطعة" : unit,
                IsWeighed = isWeighed,
                RequiresBatch = isDairyOrMeat,
                ShelfLifeDays = isDairyOrMeat ? 14 : 365,
                ReorderLevel = isWeighed ? 5m : 10m,
                LastCostPiasters = MoneyHelper.ToPiasters(costEgp),
                TaxRateId = vat14Id,
                PluCode = string.IsNullOrWhiteSpace(plu) ? null : plu,
                ImageUrl = string.IsNullOrWhiteSpace(image) ? null : $"/images/items/{image}",
                IsActive = true,
                IsFavorite = index <= 10 // First 10 items as quick favorites on Cashier
            };
            db.Items.Add(item);

            // Base unit
            db.ItemUnits.Add(new ItemUnit
            {
                TenantId = tenantId,
                ItemId = item.Id,
                UnitName = item.BaseUnit,
                Factor = 1m,
                IsDefaultSale = true
            });

            // Prices
            db.ItemPrices.Add(new ItemPrice
            {
                TenantId = tenantId,
                ItemId = item.Id,
                PriceListId = retailId,
                PricePiasters = MoneyHelper.ToPiasters(retailEgp)
            });

            // Intentionally leave every 10th item's half-wholesale unset to showcase auto-derived "محسوب"
            if (halfEgp > 0 && index % 10 != 0)
            {
                db.ItemPrices.Add(new ItemPrice
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    PriceListId = halfId,
                    PricePiasters = MoneyHelper.ToPiasters(halfEgp)
                });
            }

            if (wsEgp > 0)
            {
                db.ItemPrices.Add(new ItemPrice
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    PriceListId = wholesaleId,
                    PricePiasters = MoneyHelper.ToPiasters(wsEgp)
                });
            }

            // Primary barcode (skip duplicate or invalid)
            if (!string.IsNullOrEmpty(barcode) && usedBarcodes.Add(barcode))
            {
                db.ItemBarcodes.Add(new ItemBarcode
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    Barcode = barcode,
                    Type = BarcodeType.Factory,
                    UnitFactor = 1m,
                    UnitName = item.BaseUnit
                });
            }

            // Carton unit & ITF-14 test barcode on first item (rice) so Appendix B tests pass out-of-box
            if (code == "1001")
            {
                db.ItemUnits.Add(new ItemUnit
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    UnitName = "كرتونة (12 كيس)",
                    Factor = 12m
                });
                if (usedBarcodes.Add("16223000680398"))
                {
                    db.ItemBarcodes.Add(new ItemBarcode
                    {
                        TenantId = tenantId,
                        ItemId = item.Id,
                        Barcode = "16223000680398",
                        Type = BarcodeType.Carton,
                        UnitFactor = 12m,
                        UnitName = "كرتونة (12 كيس)"
                    });
                }
            }

            // Appendix B test barcodes mapped to real items
            if (code == "1002" && usedBarcodes.Add("12345670"))
            {
                db.ItemBarcodes.Add(new ItemBarcode
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    Barcode = "12345670",
                    Type = BarcodeType.Additional,
                    UnitFactor = 1m,
                    UnitName = item.BaseUnit
                });
            }
            if (code == "1004" && usedBarcodes.Add("0036000291452"))
            {
                db.ItemBarcodes.Add(new ItemBarcode
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    Barcode = "0036000291452",
                    Type = BarcodeType.Additional,
                    UnitFactor = 1m,
                    UnitName = item.BaseUnit
                });
            }
            if (code == "1005" && usedBarcodes.Add("ABC-123456"))
            {
                db.ItemBarcodes.Add(new ItemBarcode
                {
                    TenantId = tenantId,
                    ItemId = item.Id,
                    Barcode = "ABC-123456",
                    Type = BarcodeType.Additional,
                    UnitFactor = 1m,
                    UnitName = item.BaseUnit
                });
            }

            // Stock levels (make a few items low-stock for filter demo)
            var openingQty = isWeighed ? 25.000m : (index % 17 == 0 ? 4m : 48m);
            db.StockLevels.Add(new StockLevel
            {
                TenantId = tenantId,
                BranchId = branchId,
                ItemId = item.Id,
                Quantity = openingQty,
                AvgCostPiasters = item.LastCostPiasters
            });
            db.StockMovements.Add(new StockMovement
            {
                TenantId = tenantId,
                BranchId = branchId,
                ItemId = item.Id,
                Type = StockMovementType.Opening,
                QuantityDelta = openingQty,
                QuantityBefore = 0,
                QuantityAfter = openingQty,
                UnitCostPiasters = item.LastCostPiasters,
                ReferenceType = "Seed",
                Note = "رصيد افتتاحي تجريبي"
            });

            if (isDairyOrMeat)
            {
                var expiry = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(index % 11 == 0 ? 5 : 45));
                db.ItemBatches.Add(new ItemBatch
                {
                    TenantId = tenantId,
                    BranchId = branchId,
                    ItemId = item.Id,
                    BatchNumber = $"B-{code}-01",
                    ExpiryDate = expiry,
                    Quantity = openingQty,
                    CostPiasters = item.LastCostPiasters
                });
            }
        }
    }

    private static void SeedFallbackItems(
        RafeaDbContext db,
        Guid tenantId,
        Guid branchId,
        Guid vat14Id,
        Guid retailId,
        Guid halfId,
        Guid wholesaleId)
    {
        var grocery = new Category { TenantId = tenantId, NameAr = "بقالة", NameEn = "Grocery", SortOrder = 1 };
        var dairy = new Category { TenantId = tenantId, NameAr = "ألبان", NameEn = "Dairy", SortOrder = 2 };
        var meat = new Category { TenantId = tenantId, NameAr = "لحوم ودواجن", NameEn = "Meat", SortOrder = 3 };
        db.Categories.AddRange(grocery, dairy, meat);

        var rows = new[]
        {
            ("1001", "أرز مصري 1 كجم", "Egyptian Rice 1kg", grocery, "كيس", 3800L, (long?)3600L, 3450L, 3200L, "6223000680391", (string?)null, false, false),
            ("1002", "سكر أبيض 1 كجم", "Sugar 1kg", grocery, "كيس", 3400L, null, 3100L, 2720L, "6221031000024", null, false, false),
            ("1003", "لبن جهينة 1 لتر", "Juhayna Milk 1L", dairy, "عبوة", 4200L, 4100L, 4000L, 3600L, "6221031000079", null, false, true),
            ("2001", "جبنة رومي (كيلو)", "Roumi Cheese kg", dairy, "كيلو", 32000L, 31000L, 30000L, 25600L, "", "20001", true, true),
            ("2003", "لحمة مفرومة (كيلو)", "Minced Beef kg", meat, "كيلو", 38000L, 37000L, 36000L, 30400L, "", "20003", true, true),
        };

        foreach (var r in rows)
        {
            var item = new Item
            {
                TenantId = tenantId,
                Code = r.Item1,
                NameAr = r.Item2,
                NameEn = r.Item3,
                SearchText = ArabicNormalizer.NormalizeForSearch($"{r.Item1} {r.Item2} {r.Item3} {r.Item10} {r.Item11}"),
                CategoryId = r.Item4.Id,
                BaseUnit = r.Item5,
                LastCostPiasters = r.Item9,
                TaxRateId = vat14Id,
                PluCode = r.Item11,
                IsWeighed = r.Item12,
                RequiresBatch = r.Item13,
                IsFavorite = true
            };
            db.Items.Add(item);
            db.ItemUnits.Add(new ItemUnit { TenantId = tenantId, ItemId = item.Id, UnitName = r.Item5, Factor = 1m, IsDefaultSale = true });
            db.ItemPrices.Add(new ItemPrice { TenantId = tenantId, ItemId = item.Id, PriceListId = retailId, PricePiasters = r.Item6 });
            if (r.Item7.HasValue)
                db.ItemPrices.Add(new ItemPrice { TenantId = tenantId, ItemId = item.Id, PriceListId = halfId, PricePiasters = r.Item7.Value });
            db.ItemPrices.Add(new ItemPrice { TenantId = tenantId, ItemId = item.Id, PriceListId = wholesaleId, PricePiasters = r.Item8 });
            if (!string.IsNullOrEmpty(r.Item10))
                db.ItemBarcodes.Add(new ItemBarcode { TenantId = tenantId, ItemId = item.Id, Barcode = r.Item10, Type = BarcodeType.Factory, UnitFactor = 1m, UnitName = r.Item5 });
            db.StockLevels.Add(new StockLevel { TenantId = tenantId, BranchId = branchId, ItemId = item.Id, Quantity = 50m, AvgCostPiasters = r.Item9 });
        }
    }
}
