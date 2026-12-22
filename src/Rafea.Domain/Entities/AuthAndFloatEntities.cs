using Rafea.Domain.Common;

namespace Rafea.Domain.Entities;

public class User : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string? PinHash { get; set; }
    public bool IsActive { get; set; } = true;
    public int FailedLoginAttempts { get; set; }
    public DateTimeOffset? LockoutUntil { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }

    public List<UserRole> UserRoles { get; set; } = new();
}

public class Role : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string DisplayNameAr { get; set; } = string.Empty;
    public bool IsSystem { get; set; }
    public int MaxDiscountPercent { get; set; } = 10;

    public List<RolePermission> RolePermissions { get; set; } = new();
}

public class Permission : BaseEntity
{
    public string Key { get; set; } = string.Empty;
    public string LabelAr { get; set; } = string.Empty;
    public string GroupAr { get; set; } = string.Empty;
}

public class RolePermission : BaseEntity
{
    public Guid RoleId { get; set; }
    public Role? Role { get; set; }
    public Guid PermissionId { get; set; }
    public Permission? Permission { get; set; }
}

public class UserRole : BaseEntity
{
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public Guid RoleId { get; set; }
    public Role? Role { get; set; }
}

public class RefreshTokenRecord : BaseEntity
{
    public Guid UserId { get; set; }
    public Guid DeviceId { get; set; }
    public string Token { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public bool IsRevoked { get; set; }
}

// Section 4ج: Cash Denominations & Change Warning
public enum DenominationKind
{
    Note = 0,
    Coin = 1
}

public enum ChangeRequestStatus
{
    Sent = 0,
    InTransit = 1,
    Delivered = 2
}

public class DenominationSetting : BaseEntity
{
    public Guid BranchId { get; set; }
    public long ValuePiasters { get; set; }
    public string LabelAr { get; set; } = string.Empty;
    public DenominationKind Kind { get; set; }
    public int MinCount { get; set; }
    public int TargetCount { get; set; }
    public bool IsActive { get; set; } = true;
}

public class ShiftFloatLine : BaseEntity
{
    public Guid ShiftId { get; set; }
    public long DenominationPiasters { get; set; }
    public int OpeningCount { get; set; }
    public int ExpectedCount { get; set; }
    public int? CountedCount { get; set; }
    public int? Difference { get; set; }
    public bool IsEstimated { get; set; }
}

public class DrawerMovement : BaseEntity
{
    public Guid ShiftId { get; set; }
    public long DenominationPiasters { get; set; }
    public int Delta { get; set; }
    public string Reason { get; set; } = "Sale";
    public Guid? ReferenceId { get; set; }
}

public class ChangeRequest : BaseEntity
{
    public Guid BranchId { get; set; }
    public Guid ShiftId { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;
    public string LinesJson { get; set; } = "[]";
    public ChangeRequestStatus Status { get; set; } = ChangeRequestStatus.Sent;
    public DateTimeOffset? DeliveredAt { get; set; }
    public string? DeliveredBy { get; set; }
    public int? DelaySeconds { get; set; }
    public string? Notes { get; set; }
}

public class ChangeEvent : BaseEntity
{
    public Guid ShiftId { get; set; }
    public string Type { get; set; } = string.Empty; // LowFloat | NoChangeForNote | RequestSent | Delivered | Blocked
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Guid? SaleId { get; set; }
    public long? DenominationPiasters { get; set; }
    public long? AmountNeededPiasters { get; set; }
    public string? Note { get; set; }
}
