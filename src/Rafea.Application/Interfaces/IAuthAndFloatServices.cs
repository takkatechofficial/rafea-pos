using Rafea.Application.Common;
using Rafea.Shared.Dtos;

namespace Rafea.Application.Interfaces;

public interface IAuthService
{
    Task<AppResult<LoginResponseDto>> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<AppResult<LoginResponseDto>> RefreshAsync(RefreshRequest request, CancellationToken ct = default);
    Task LogoutAsync(Guid deviceId, CancellationToken ct = default);
    Task<AppResult<ElevateResponseDto>> ElevateAsync(ElevatePermissionRequest request, CancellationToken ct = default);
    bool ValidateElevatedToken(string? token, string requiredPermission);
}

public interface IFloatService
{
    Task<List<DenominationCountDto>> GetBranchDenominationsAsync(CancellationToken ct = default);
    Task<ShiftFloatStatusDto?> GetShiftFloatAsync(Guid shiftId, CancellationToken ct = default);
    Task<AppResult<ShiftSummaryDto>> OpenShiftWithFloatAsync(OpenShiftWithFloatRequest request, CancellationToken ct = default);
    Task<AppResult<ShiftSummaryDto>> CloseShiftWithFloatAsync(Guid shiftId, CloseShiftWithFloatRequest request, CancellationToken ct = default);
    Task<ChangeCheckResultDto> CheckChangeAsync(Guid shiftId, long amountPiasters, CancellationToken ct = default);
    Task RecordSaleCashDrawerAsync(Guid shiftId, long receivedPiasters, long changeDuePiasters, Guid saleId, CancellationToken ct = default);
    Task<List<ChangeRequestDto>> GetChangeRequestsAsync(CancellationToken ct = default);
    Task<AppResult<ChangeRequestDto>> CreateChangeRequestAsync(CreateChangeRequestDto request, CancellationToken ct = default);
    Task<AppResult<ChangeRequestDto>> DeliverChangeRequestAsync(Guid id, CancellationToken ct = default);
}
