namespace Rafea.Domain.Enums;

public enum BarcodeType
{
    Factory = 0,
    Carton = 1,
    Scale = 2,
    Additional = 3
}

public enum PriceListKind
{
    Retail = 0,
    HalfWholesale = 1,
    Wholesale = 2,
    Custom = 3
}

public enum StockMovementType
{
    Opening = 0,
    Sale = 1,
    Purchase = 2,
    SaleReturn = 3,
    PurchaseReturn = 4,
    TransferIn = 5,
    TransferOut = 6,
    Adjustment = 7,
    Wastage = 8
}

public enum SaleStatus
{
    Completed = 0,
    Voided = 1,
    Returned = 2
}

public enum PaymentMethod
{
    Cash = 0,
    Card = 1,
    Wallet = 2,
    Credit = 3,
    Points = 4
}

public enum ShiftStatus
{
    Open = 0,
    Closed = 1
}

public enum ScaleValueMode
{
    Price = 0,
    Weight = 1
}
