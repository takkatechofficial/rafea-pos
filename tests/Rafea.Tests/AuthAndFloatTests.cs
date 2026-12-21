using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Rafea.Domain.Common;
using Rafea.Infrastructure.Persistence;
using Rafea.Infrastructure.Services;
using Rafea.Shared.Dtos;
using Xunit;

namespace Rafea.Tests;

public class AuthAndFloatTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly RafeaDbContext _db;
    private readonly DefaultTenantContext _tenant;
    private readonly AuthService _auth;
    private readonly FloatService _float;

    public AuthAndFloatTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _tenant = new DefaultTenantContext();
        var options = new DbContextOptionsBuilder<RafeaDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new RafeaDbContext(options, _tenant);
        SeedDataLoader.EnsureSeededAsync(_db).GetAwaiter().GetResult();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "TestSigningKey_For_Rafea_2026_SuperMarket_32Bytes!"
            })
            .Build();

        _auth = new AuthService(_db, _tenant, config);
        _float = new FloatService(_db, _tenant, _auth);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Login_WorksForCashierAndOwner_AndLocksAfter5Failures()
    {
        var cashierLogin = await _auth.LoginAsync(new LoginRequest("01013818318", "1234", null, "كاشير 1"));
        Assert.True(cashierLogin.IsSuccess);
        Assert.Equal("Cashier", cashierLogin.Value!.User.RoleName);
        Assert.Equal(10, cashierLogin.Value.User.MaxDiscountPercent);
        Assert.DoesNotContain("sales.price_override", cashierLogin.Value.User.Permissions);

        // 5 failed attempts on owner account => lockout 429
        for (int i = 0; i < 5; i++)
        {
            var bad = await _auth.LoginAsync(new LoginRequest("01000000001", "9999"));
            Assert.False(bad.IsSuccess);
            Assert.Equal(401, bad.Error!.StatusCode);
        }

        var locked = await _auth.LoginAsync(new LoginRequest("01000000001", "1234"));
        Assert.False(locked.IsSuccess);
        Assert.Equal(429, locked.Error!.StatusCode);
        Assert.Equal("ACCOUNT_LOCKED", locked.Error.Code);
    }

    [Fact]
    public async Task ManagerPin_ElevatesCashierAction_AndRejectsWrongPin()
    {
        var badPin = await _auth.ElevateAsync(new ElevatePermissionRequest("sales.price_override", "0000"));
        Assert.False(badPin.IsSuccess);
        Assert.Equal(403, badPin.Error!.StatusCode);

        var okPin = await _auth.ElevateAsync(new ElevatePermissionRequest("sales.price_override", "1234"));
        Assert.True(okPin.IsSuccess);
        Assert.True(_auth.ValidateElevatedToken(okPin.Value!.ElevatedToken, "sales.price_override"));
        Assert.False(_auth.ValidateElevatedToken(okPin.Value.ElevatedToken, "users.manage"));
    }

    [Fact]
    public async Task OpenShift_BelowMinimumFloat_IsBlocked_UntilManagerPinProvided()
    {
        // Close default shift first
        await _float.CloseShiftWithFloatAsync(RafeaConstants.DefaultShiftId, new CloseShiftWithFloatRequest(150000));

        // Attempt open with only 3× 10 EGP notes (below min 15) and 500 EGP total
        var lowLines = new List<DenominationInput>
        {
            new(20000, 2),
            new(5000, 1),
            new(2000, 1),
            new(1000, 3) // only 30 EGP in 10s
        };

        var blocked = await _float.OpenShiftWithFloatAsync(new OpenShiftWithFloatRequest(50000, lowLines));
        Assert.False(blocked.IsSuccess);
        Assert.Equal(403, blocked.Error!.StatusCode);
        Assert.Equal("FLOAT_BELOW_MINIMUM", blocked.Error.Code);

        // Elevate with Manager PIN for shift.open_short
        var elevated = await _auth.ElevateAsync(new ElevatePermissionRequest("shift.open_short", "1234"));
        Assert.True(elevated.IsSuccess);

        var allowed = await _float.OpenShiftWithFloatAsync(
            new OpenShiftWithFloatRequest(50000, lowLines, ElevatedToken: elevated.Value!.ElevatedToken));
        Assert.True(allowed.IsSuccess);

        // Pre-payment change check for 45.00 EGP (4500 piasters):
        // Customer assumed to pay 100 EGP (10000) -> needs 55.00 EGP change (50+5), we have 0× 5 EGP notes!
        var chk = await _float.CheckChangeAsync(allowed.Value!.Id, 4500);
        Assert.False(chk.CanMakeChange);
        Assert.NotNull(chk.WarningAr);
        Assert.NotEmpty(chk.SuggestedRequestLines);

        // Request change and deliver it -> drawer gets restocked and delay is recorded
        var reqRes = await _float.CreateChangeRequestAsync(new CreateChangeRequestDto(
            allowed.Value.Id, new List<DenominationInput> { new(500, 10), new(1000, 10) }, "عاجل"));
        Assert.True(reqRes.IsSuccess);

        var delivRes = await _float.DeliverChangeRequestAsync(reqRes.Value!.Id);
        Assert.True(delivRes.IsSuccess);
        Assert.Equal("Delivered", delivRes.Value!.Status);
        Assert.NotNull(delivRes.Value.DelaySeconds);

        // Now change check for 45.00 EGP passes!
        var chkAfter = await _float.CheckChangeAsync(allowed.Value.Id, 4500);
        Assert.True(chkAfter.CanMakeChange);
    }
}
