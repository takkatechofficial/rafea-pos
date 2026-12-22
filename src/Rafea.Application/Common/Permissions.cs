namespace Rafea.Application.Common;

/// <summary>
/// Single source of truth for all permission keys used across DB seeding,
/// JWT/bearer token claims, ASP.NET Core authorization policies, and UI checks.
/// </summary>
public static class Perm
{
    // Sales
    public const string SalesCreate = "sales.create";
    public const string SalesDiscount = "sales.discount";
    public const string SalesVoid = "sales.void";
    public const string SalesViewAll = "sales.view.all";
    public const string SalesPriceOverride = "sales.price_override";
    public const string ReturnsCreate = "returns.create";

    // Items & Stock
    public const string ItemsView = "items.view";
    public const string ItemsManage = "items.manage";
    public const string StockView = "stock.view";
    public const string StockAdjust = "stock.adjust";
    public const string StockCount = "stock.count";

    // Purchasing & Suppliers
    public const string Purchases = "purchases.manage";
    public const string Suppliers = "suppliers.view";

    // Finance, Reports & Admin (Owner / Manager only)
    public const string Reports = "reports.view";
    public const string Profit = "profit.view";
    public const string Settings = "settings.manage";
    public const string Audit = "audit.view";
    public const string Customers = "customers.view";
    public const string Users = "users.manage";

    // Shifts & Float
    public const string ShiftOpen = "shift.open";
    public const string ShiftOpenShort = "shift.open_short";
    public const string ShiftClose = "shift.close";
    public const string ShiftCloseOther = "shift.close_other";
    public const string ShiftViewOwn = "shift.view.own";
    public const string ShiftViewAll = "shift.view.all";
    public const string ShiftFloat = "shift.float";

    // Online Orders
    public const string Orders = "orders.manage";
    public const string OrdersVerify = "orders.verify.payment";
}
