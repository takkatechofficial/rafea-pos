using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rafea.Application.Common;
using Rafea.Application.Interfaces;
using Rafea.Domain.Entities;
using Rafea.Domain.Enums;
using Rafea.Infrastructure.Persistence;
using Rafea.Shared.Dtos;
using Rafea.Shared.Money;

namespace Rafea.Infrastructure.Services;

public sealed class FloatService : IFloatService
{
    private readonly RafeaDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly IAuthService _auth;

    public FloatService(RafeaDbContext db, ITenantContext tenant, IAuthService auth)
    {
        _db = db;
        _tenant = tenant;
        _auth = auth;
    }

    public async Task<List<DenominationCountDto>> GetBranchDenominationsAsync(CancellationToken ct = default)
    {
        var settings = await _db.DenominationSettings
            .AsNoTracking()
            .Where(d => d.BranchId == _tenant.BranchId && d.IsActive)
            .OrderByDescending(d => d.ValuePiasters)
            .ToListAsync(ct);

        return settings.Select(d => new DenominationCountDto(
            d.ValuePiasters,
            d.LabelAr,
            d.Kind.ToString(),
            d.TargetCount,
            d.MinCount,
            d.TargetCount)).ToList();
    }

    public async Task<ShiftFloatStatusDto?> GetShiftFloatAsync(Guid shiftId, CancellationToken ct = default)
    {
        var shift = await _db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null) return null;

        var settings = await _db.DenominationSettings
            .AsNoTracking()
            .Where(d => d.BranchId == shift.BranchId && d.IsActive)
            .OrderByDescending(d => d.ValuePiasters)
            .ToListAsync(ct);

        var lines = await _db.ShiftFloatLines
            .AsNoTracking()
            .Where(l => l.ShiftId == shiftId)
            .ToDictionaryAsync(l => l.DenominationPiasters, ct);

        var list = new List<DenominationCountDto>();
        var warnings = new List<string>();
        long total = 0;
        bool hasLow = false;

        foreach (var s in settings)
        {
            var count = lines.TryGetValue(s.ValuePiasters, out var fl) ? fl.ExpectedCount : 0;
            var isEst = fl?.IsEstimated ?? false;
            total += s.ValuePiasters * count;

            if (count < s.MinCount)
            {
                hasLow = true;
                warnings.Add($"فكة {s.LabelAr} قربت تخلص ({count} متبقية من حد {s.MinCount})");
            }

            list.Add(new DenominationCountDto(
                s.ValuePiasters, s.LabelAr, s.Kind.ToString(), count, s.MinCount, s.TargetCount, isEst));
        }

        // Estimate capacity: how many 200 EGP / 100 EGP change cycles can be served before critical small notes (10/5/1) run out
        var tens = list.FirstOrDefault(x => x.ValuePiasters == 1000)?.Count ?? 0;
        var fives = list.FirstOrDefault(x => x.ValuePiasters == 500)?.Count ?? 0;
        var ones = list.FirstOrDefault(x => x.ValuePiasters == 100)?.Count ?? 0;
        var capacity = Math.Max(0, Math.Min(tens, Math.Min(fives * 2, ones / 2)));

        return new ShiftFloatStatusDto(shiftId, total, capacity, hasLow, list, warnings);
    }

    public async Task<AppResult<ShiftSummaryDto>> OpenShiftWithFloatAsync(
        OpenShiftWithFloatRequest req,
        CancellationToken ct = default)
    {
        var openExists = await _db.Shifts.AnyAsync(s => s.DeviceId == _tenant.DeviceId && s.Status == ShiftStatus.Open, ct);
        if (openExists)
            return AppResult<ShiftSummaryDto>.Fail("SHIFT_ALREADY_OPEN", "توجد وردية مفتوحة بالفعل على هذا الجهاز", 409);

        var settings = await _db.DenominationSettings
            .AsNoTracking()
            .Where(d => d.BranchId == _tenant.BranchId && d.IsActive)
            .OrderByDescending(d => d.ValuePiasters)
            .ToListAsync(ct);

        var counts = new Dictionary<long, int>();
        if (req.FloatLines is { Count: > 0 } && !req.IsQuickEstimate)
        {
            foreach (var fl in req.FloatLines)
                counts[fl.DenominationPiasters] = Math.Max(0, fl.Count);
        }
        else
        {
            // Quick estimate distribution from total OpeningCashPiasters
            var remaining = Math.Max(0, req.OpeningCashPiasters);
            foreach (var s in settings.OrderBy(x => x.ValuePiasters))
            {
                var targetBytes = Math.Min(s.TargetCount, (int)(remaining / s.ValuePiasters));
                counts[s.ValuePiasters] = targetBytes;
                remaining -= targetBytes * s.ValuePiasters;
            }
            foreach (var s in settings.OrderByDescending(x => x.ValuePiasters))
            {
                if (remaining < s.ValuePiasters) continue;
                var extra = (int)(remaining / s.ValuePiasters);
                counts[s.ValuePiasters] = counts.GetValueOrDefault(s.ValuePiasters) + extra;
                remaining -= extra * s.ValuePiasters;
            }
        }

        long totalFloat = settings.Sum(s => s.ValuePiasters * counts.GetValueOrDefault(s.ValuePiasters));
        if (totalFloat == 0 && req.OpeningCashPiasters > 0)
            totalFloat = req.OpeningCashPiasters;

        long minRequiredTotal = settings.Sum(s => s.ValuePiasters * s.MinCount);
        var belowMinDenoms = settings
            .Where(s => counts.GetValueOrDefault(s.ValuePiasters) < s.MinCount)
            .Select(s => s.LabelAr)
            .ToList();

        if (totalFloat < minRequiredTotal || belowMinDenoms.Count > 0)
        {
            if (!_auth.ValidateElevatedToken(req.ElevatedToken, "shift.open_short"))
            {
                return AppResult<ShiftSummaryDto>.Fail(
                    "FLOAT_BELOW_MINIMUM",
                    "العهدة أو الفكة أقل من الحد الأدنى — يلزم رقم المدير للمتابعة",
                    403,
                    belowMinDenoms.Count > 0
                        ? $"فئات ناقصة: {string.Join("، ", belowMinDenoms)}"
                        : $"الحد الأدنى للعهدة {MoneyHelper.FormatEgp(minRequiredTotal)}");
            }
        }

        var nextNum = (await _db.Shifts.CountAsync(s => s.BranchId == _tenant.BranchId, ct)) + 1;
        var shift = new Shift
        {
            BranchId = _tenant.BranchId,
            DeviceId = _tenant.DeviceId,
            UserId = _tenant.UserId,
            ShiftNumber = nextNum,
            OpeningCashPiasters = totalFloat,
            ExpectedCashPiasters = totalFloat,
            Status = ShiftStatus.Open,
            Notes = req.Notes
        };
        _db.Shifts.Add(shift);

        foreach (var s in settings)
        {
            var c = counts.GetValueOrDefault(s.ValuePiasters);
            _db.ShiftFloatLines.Add(new ShiftFloatLine
            {
                ShiftId = shift.Id,
                DenominationPiasters = s.ValuePiasters,
                OpeningCount = c,
                ExpectedCount = c,
                IsEstimated = req.IsQuickEstimate
            });
        }

        await _db.SaveChangesAsync(ct);
        var shiftSvc = new ShiftService(_db, _tenant);
        return AppResult<ShiftSummaryDto>.Ok((await shiftSvc.GetShiftSummaryAsync(shift.Id, ct))!);
    }

    public async Task<AppResult<ShiftSummaryDto>> CloseShiftWithFloatAsync(
        Guid shiftId,
        CloseShiftWithFloatRequest req,
        CancellationToken ct = default)
    {
        var shift = await _db.Shifts.FirstOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null)
            return AppResult<ShiftSummaryDto>.Fail("SHIFT_NOT_FOUND", "الوردية غير موجودة", 404);
        if (shift.Status == ShiftStatus.Closed)
            return AppResult<ShiftSummaryDto>.Fail("SHIFT_ALREADY_CLOSED", "الوردية مقفولة بالفعل", 409);

        var floatLines = await _db.ShiftFloatLines
            .Where(l => l.ShiftId == shiftId)
            .ToListAsync(ct);

        long countedTotal = req.CountedCashPiasters;
        if (req.CountedLines is { Count: > 0 })
        {
            countedTotal = 0;
            foreach (var input in req.CountedLines)
            {
                countedTotal += input.DenominationPiasters * Math.Max(0, input.Count);
                var line = floatLines.FirstOrDefault(l => l.DenominationPiasters == input.DenominationPiasters);
                if (line is not null)
                {
                    line.CountedCount = Math.Max(0, input.Count);
                    line.Difference = line.CountedCount.Value - line.ExpectedCount;
                }
            }
        }

        var shiftSvc = new ShiftService(_db, _tenant);
        var summary = (await shiftSvc.GetShiftSummaryAsync(shiftId, ct))!;

        shift.CountedCashPiasters = countedTotal;
        shift.ExpectedCashPiasters = summary.ExpectedCashPiasters;
        shift.DifferencePiasters = countedTotal - summary.ExpectedCashPiasters;
        shift.ClosedAt = DateTimeOffset.UtcNow;
        shift.Status = ShiftStatus.Closed;
        shift.Notes = req.Notes ?? shift.Notes;

        await _db.SaveChangesAsync(ct);
        return AppResult<ShiftSummaryDto>.Ok((await shiftSvc.GetShiftSummaryAsync(shiftId, ct))!);
    }

    public async Task<ChangeCheckResultDto> CheckChangeAsync(
        Guid shiftId,
        long amountPiasters,
        CancellationToken ct = default)
    {
        if (amountPiasters <= 0)
            return new ChangeCheckResultDto(true, amountPiasters, 0, 0, null, new());

        var floatStatus = await GetShiftFloatAsync(shiftId, ct);
        if (floatStatus is null)
            return new ChangeCheckResultDto(true, amountPiasters, 0, 0, null, new());

        // Typical largest note customer pays with in Egypt based on invoice total
        long assumedNote = amountPiasters <= 5000 ? 10000 : 20000; // 100 EGP or 200 EGP
        if (amountPiasters > 20000)
            assumedNote = ((amountPiasters / 20000) + 1) * 20000;

        long changeNeeded = assumedNote - amountPiasters;
        if (changeNeeded <= 0)
            return new ChangeCheckResultDto(true, amountPiasters, assumedNote, 0, null, new());

        // Greedy check against current drawer denomination counts
        var available = floatStatus.Denominations
            .OrderByDescending(d => d.ValuePiasters)
            .ToDictionary(d => d.ValuePiasters, d => d.Count);

        long remaining = changeNeeded;
        foreach (var d in floatStatus.Denominations.OrderByDescending(x => x.ValuePiasters))
        {
            if (remaining < d.ValuePiasters) continue;
            var have = available.GetValueOrDefault(d.ValuePiasters);
            var take = Math.Min(have, (int)(remaining / d.ValuePiasters));
            remaining -= take * d.ValuePiasters;
        }

        if (remaining == 0)
            return new ChangeCheckResultDto(true, amountPiasters, assumedNote, changeNeeded, null, new());

        var suggested = floatStatus.Denominations
            .Where(d => d.Count < d.TargetCount && d.ValuePiasters <= 5000)
            .Select(d => new DenominationInput(d.ValuePiasters, Math.Max(5, d.TargetCount - d.Count)))
            .ToList();

        var warning = $"مش هتقدر ترجّع باقي {MoneyHelper.FormatEgp(changeNeeded)} من {MoneyHelper.FormatEgp(assumedNote)}";
        return new ChangeCheckResultDto(false, amountPiasters, assumedNote, changeNeeded, warning, suggested);
    }

    public async Task RecordSaleCashDrawerAsync(
        Guid shiftId,
        long receivedPiasters,
        long changeDuePiasters,
        Guid saleId,
        CancellationToken ct = default)
    {
        var lines = await _db.ShiftFloatLines
            .Where(l => l.ShiftId == shiftId)
            .OrderByDescending(l => l.DenominationPiasters)
            .ToListAsync(ct);

        if (lines.Count == 0) return;

        // Add received notes greedily
        var remIn = receivedPiasters;
        foreach (var l in lines)
        {
            if (remIn < l.DenominationPiasters) continue;
            var cnt = (int)(remIn / l.DenominationPiasters);
            l.ExpectedCount += cnt;
            remIn -= cnt * l.DenominationPiasters;
            _db.DrawerMovements.Add(new DrawerMovement
            {
                ShiftId = shiftId,
                DenominationPiasters = l.DenominationPiasters,
                Delta = cnt,
                Reason = "SaleIn",
                ReferenceId = saleId
            });
        }

        // Deduct change greedily
        var remOut = changeDuePiasters;
        foreach (var l in lines)
        {
            if (remOut < l.DenominationPiasters || l.ExpectedCount <= 0) continue;
            var cnt = Math.Min(l.ExpectedCount, (int)(remOut / l.DenominationPiasters));
            if (cnt <= 0) continue;
            l.ExpectedCount -= cnt;
            remOut -= cnt * l.DenominationPiasters;
            _db.DrawerMovements.Add(new DrawerMovement
            {
                ShiftId = shiftId,
                DenominationPiasters = l.DenominationPiasters,
                Delta = -cnt,
                Reason = "SaleChangeOut",
                ReferenceId = saleId
            });
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<ChangeRequestDto>> GetChangeRequestsAsync(CancellationToken ct = default)
    {
        var list = (await _db.ChangeRequests
            .AsNoTracking()
            .Where(r => r.BranchId == _tenant.BranchId)
            .ToListAsync(ct))
            .OrderByDescending(r => r.RequestedAt)
            .ToList();

        return list.Select(MapChangeRequest).ToList();
    }

    public async Task<AppResult<ChangeRequestDto>> CreateChangeRequestAsync(
        CreateChangeRequestDto req,
        CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0)
            return AppResult<ChangeRequestDto>.Fail("CHANGE_LINES_REQUIRED", "حدد فئات الفكة المطلوبة", 400);

        var cr = new ChangeRequest
        {
            BranchId = _tenant.BranchId,
            ShiftId = req.ShiftId,
            RequestedBy = _tenant.UserId,
            RequestedAt = DateTimeOffset.UtcNow,
            LinesJson = JsonSerializer.Serialize(req.Lines),
            Status = ChangeRequestStatus.Sent,
            Notes = req.Notes
        };
        _db.ChangeRequests.Add(cr);
        _db.ChangeEvents.Add(new ChangeEvent
        {
            ShiftId = req.ShiftId,
            Type = "RequestSent",
            Note = req.Notes
        });

        await _db.SaveChangesAsync(ct);
        return AppResult<ChangeRequestDto>.Ok(MapChangeRequest(cr));
    }

    public async Task<AppResult<ChangeRequestDto>> DeliverChangeRequestAsync(Guid id, CancellationToken ct = default)
    {
        var cr = await _db.ChangeRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (cr is null)
            return AppResult<ChangeRequestDto>.Fail("CHANGE_REQUEST_NOT_FOUND", "طلب الفكة غير موجود", 404);
        if (cr.Status == ChangeRequestStatus.Delivered)
            return AppResult<ChangeRequestDto>.Ok(MapChangeRequest(cr));

        var now = DateTimeOffset.UtcNow;
        cr.Status = ChangeRequestStatus.Delivered;
        cr.DeliveredAt = now;
        cr.DeliveredBy = _tenant.UserId;
        cr.DelaySeconds = Math.Max(0, (int)(now - cr.RequestedAt).TotalSeconds);

        var lines = JsonSerializer.Deserialize<List<DenominationInput>>(cr.LinesJson) ?? new();
        var shiftLines = await _db.ShiftFloatLines.Where(l => l.ShiftId == cr.ShiftId).ToListAsync(ct);
        foreach (var l in lines)
        {
            var sl = shiftLines.FirstOrDefault(x => x.DenominationPiasters == l.DenominationPiasters);
            if (sl is not null)
            {
                sl.ExpectedCount += l.Count;
                _db.DrawerMovements.Add(new DrawerMovement
                {
                    ShiftId = cr.ShiftId,
                    DenominationPiasters = l.DenominationPiasters,
                    Delta = l.Count,
                    Reason = "ChangeRequest",
                    ReferenceId = cr.Id
                });
            }
        }

        _db.ChangeEvents.Add(new ChangeEvent
        {
            ShiftId = cr.ShiftId,
            Type = "Delivered",
            Note = $"زمن التسليم: {cr.DelaySeconds} ثانية"
        });

        await _db.SaveChangesAsync(ct);
        return AppResult<ChangeRequestDto>.Ok(MapChangeRequest(cr));
    }

    private static ChangeRequestDto MapChangeRequest(ChangeRequest cr)
    {
        var lines = JsonSerializer.Deserialize<List<DenominationInput>>(cr.LinesJson) ?? new();
        return new ChangeRequestDto(
            cr.Id, cr.ShiftId, cr.RequestedBy, cr.RequestedAt,
            cr.Status.ToString(), cr.DeliveredAt, cr.DeliveredBy,
            cr.DelaySeconds, lines, cr.Notes);
    }
}
