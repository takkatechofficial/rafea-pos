namespace Rafea.Shared.Dtos;

// --- Auth & RBAC DTOs ---
public sealed record LoginRequest(
    string Phone,
    string Password,
    Guid? DeviceId = null,
    string? DeviceName = null);

public sealed record RefreshRequest(string RefreshToken, Guid DeviceId);

public sealed record ElevatePermissionRequest(string Permission, string Pin);

public sealed record AuthUserDto(
    Guid Id,
    string Name,
    string Phone,
    string RoleName,
    string RoleDisplayAr,
    int MaxDiscountPercent,
    List<string> Permissions);

public sealed record LoginResponseDto(
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    AuthUserDto User,
    Guid BranchId,
    string BranchName,
    Guid DeviceId,
    string DeviceName);

public sealed record ElevateResponseDto(
    string ElevatedToken,
    string Permission,
    DateTimeOffset ExpiresAt);

// --- Denomination & Change Warning DTOs (Section 4ج) ---
public sealed record DenominationCountDto(
    long ValuePiasters,
    string LabelAr,
    string Kind,
    int Count,
    int MinCount,
    int TargetCount,
    bool IsEstimated = false);

public sealed record DenominationInput(long DenominationPiasters, int Count);

public sealed record ShiftFloatStatusDto(
    Guid ShiftId,
    long TotalPiasters,
    int FloatCapacitySales,
    bool HasLowFloat,
    List<DenominationCountDto> Denominations,
    List<string> WarningsAr);

public sealed record ChangeCheckResultDto(
    bool CanMakeChange,
    long AmountPiasters,
    long AssumedNotePiasters,
    long ExpectedChangePiasters,
    string? WarningAr,
    List<DenominationInput> SuggestedRequestLines);

public sealed record OpenShiftWithFloatRequest(
    long OpeningCashPiasters,
    List<DenominationInput>? FloatLines = null,
    bool IsQuickEstimate = false,
    string? ElevatedToken = null,
    string? Notes = null);

public sealed record CloseShiftWithFloatRequest(
    long CountedCashPiasters,
    List<DenominationInput>? CountedLines = null,
    string? Notes = null);

public sealed record CreateChangeRequestDto(
    Guid ShiftId,
    List<DenominationInput> Lines,
    string? Notes = null);

public sealed record ChangeRequestDto(
    Guid Id,
    Guid ShiftId,
    string RequestedBy,
    DateTimeOffset RequestedAt,
    string Status,
    DateTimeOffset? DeliveredAt,
    string? DeliveredBy,
    int? DelaySeconds,
    List<DenominationInput> Lines,
    string? Notes);
