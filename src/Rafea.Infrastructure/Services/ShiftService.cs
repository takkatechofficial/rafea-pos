using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Dtos;

namespace Rafea.Infrastructure.Services;

public sealed class ShiftService : IShiftService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;

    public ShiftService(RafeaDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<ShiftSummaryDto?> GetCurrentShiftAsync(CancellationToken ct = default)
    {
        var shift = await _db.Shifts
            .AsNoTracking()
            .Where(s => s.DeviceId == _tenant.DeviceId && s.Status == ShiftStatus.Open)
            .OrderByDescending(s => s.ShiftNumber)
            .FirstOrDefaultAsync(ct);

        return shift is null ? null : await BuildSummaryAsync(shift, ct);
    }

    public async Task<ShiftSummaryDto?> GetShiftSummaryAsync(Guid id, CancellationToken ct = default)
    {
        var shift = await _db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        return shift is null ? null : await BuildSummaryAsync(shift, ct);
    }

    public async Task<AppResult<ShiftSummaryDto>> OpenShiftAsync(OpenShiftRequest req, CancellationToken ct = default)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

        var openExists = await _db.Shifts.AnyAsync(s => s.DeviceId == _tenant.DeviceId && s.Status == ShiftStatus.Open, ct);
        if (openExists)
            return AppResult<ShiftSummaryDto>.Fail("SHIFT_ALREADY_OPEN", "توجد وردية مفتوحة بالفعل على هذا الجهاز", 409);

        var nextNum = (await _db.Shifts.CountAsync(s => s.BranchId == _tenant.BranchId, ct)) + 1;
        var shift = new Shift
        {
            BranchId = _tenant.BranchId,
            DeviceId = _tenant.DeviceId,
            UserId = _tenant.UserId,
            ShiftNumber = nextNum,
            OpeningCashPiasters = Math.Max(0, req.OpeningCashPiasters),
            ExpectedCashPiasters = Math.Max(0, req.OpeningCashPiasters),
            Status = ShiftStatus.Open,
            Notes = req.Notes
        };
        _db.Shifts.Add(shift);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return AppResult<ShiftSummaryDto>.Ok(await BuildSummaryAsync(shift, ct));
    }

    public async Task<AppResult<ShiftSummaryDto>> CloseShiftAsync(Guid id, CloseShiftRequest req, CancellationToken ct = default)
    {
        var shift = await _db.Shifts.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (shift is null)
            return AppResult<ShiftSummaryDto>.Fail("SHIFT_NOT_FOUND", "الوردية غير موجودة", 404);
        if (shift.Status == ShiftStatus.Closed)
            return AppResult<ShiftSummaryDto>.Fail("SHIFT_ALREADY_CLOSED", "الوردية مقفولة بالفعل", 409);

        var summary = await BuildSummaryAsync(shift, ct);
        shift.CountedCashPiasters = Math.Max(0, req.CountedCashPiasters);
        shift.ExpectedCashPiasters = summary.ExpectedCashPiasters;
        shift.DifferencePiasters = shift.CountedCashPiasters.Value - summary.ExpectedCashPiasters;
        shift.ClosedAt = DateTimeOffset.UtcNow;
        shift.Status = ShiftStatus.Closed;
        shift.Notes = req.Notes ?? shift.Notes;

        await _db.SaveChangesAsync(ct);
        return AppResult<ShiftSummaryDto>.Ok(await BuildSummaryAsync(shift, ct));
    }

    private async Task<ShiftSummaryDto> BuildSummaryAsync(Shift shift, CancellationToken ct)
    {
        var sales = await _db.Sales
            .AsNoTracking()
            .Include(s => s.Payments)
            .Where(s => s.ShiftId == shift.Id && s.Status == SaleStatus.Completed)
            .ToListAsync(ct);

        long cashSales = 0, cardSales = 0, walletSales = 0, creditSales = 0;
        long totalSales = 0, totalTax = 0, totalDiscount = 0;

        foreach (var s in sales)
        {
            totalSales += s.TotalPiasters;
            totalTax += s.TaxTotalPiasters;
            totalDiscount += s.DiscountTotalPiasters;

            long saleCash = 0;
            foreach (var p in s.Payments)
            {
                switch (p.Method)
                {
                    case PaymentMethod.Cash: saleCash += p.AmountPiasters; break;
                    case PaymentMethod.Card: cardSales += p.AmountPiasters; break;
                    case PaymentMethod.Wallet: walletSales += p.AmountPiasters; break;
                    case PaymentMethod.Credit: creditSales += p.AmountPiasters; break;
                }
            }
            cashSales += Math.Max(0, saleCash - s.ChangeDuePiasters);
        }

        var count = sales.Count;
        var avg = count > 0 ? totalSales / count : 0;
        var expected = shift.OpeningCashPiasters + cashSales;

        return new ShiftSummaryDto(
            shift.Id,
            shift.ShiftNumber,
            shift.Status.ToString(),
            shift.OpenedAt,
            shift.ClosedAt,
            shift.OpeningCashPiasters,
            cashSales,
            cardSales,
            walletSales,
            creditSales,
            totalSales,
            totalTax,
            totalDiscount,
            count,
            avg,
            expected,
            shift.CountedCashPiasters,
            shift.DifferencePiasters);
    }
}
