using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Anchal.Application.CommissionerMonitoring.Auth;
using Anchal.Application.CommissionerMonitoring.DTOs;
using Anchal.Application.CommissionerMonitoring.Services;
using Anchal.Domain.CommissionerMonitoring;
using Anchal.Domain.CommissionerMonitoring.Rules;
using Anchal.Infrastructure.CommissionerMonitoring.Persistence;

namespace Anchal.Tests.CommissionerMonitoring.Application;

/// Data correction is reported in four parts, 26 to 29, under the heading 7. These hold what that does to the
/// ledger: an office set up before the parts existed can file against them, each part keeps its own pending, the
/// heading is refused, and every roll-up still adds up.
public sealed class DataCorrectionLinesTests
{
    private static readonly DateOnly Day1 = new(2026, 10, 1);
    private static readonly DateOnly Day2 = new(2026, 10, 2);
    private static readonly DateOnly Day3 = new(2026, 10, 3);

    private static EntryInput Input(int service, DateOnly date, long received = 0, long completed = 0, long amountPaise = 0) =>
        new(service, date, "Ward 1", received, completed, 0, amountPaise, 0, 0, 0, 0, null, "");

    private static async Task<IReadOnlyList<ServiceRowDto>> Services(Fixture f, PeriodFilter filter) =>
        (await f.Service.GetDashboardServicesAsync(f.Commissioner, filter)).Value!.Data.Rows;

    private static async Task<IReadOnlyList<DayRowDto>> Days(Fixture f, PeriodFilter filter) =>
        (await f.Service.GetDashboardDaysAsync(f.Commissioner, filter)).Value!.Data.Rows;

    private static async Task<IReadOnlyList<MonitoringRowDto>> Anchals(Fixture f, PeriodFilter filter) =>
        (await f.Service.GetDashboardAsync(f.Commissioner, filter)).Value!.Data.Rows;

    private static readonly int[] Parts = [26, 27, 28, 29];

    [Fact]
    public async Task AnOfficeSetUpBeforeTheFourPartsCanFileAgainstOneOfThem()
    {
        await using var f = await Fixture.CreateLegacy();

        var saved = await f.TrySave(1, Input(26, Day1, received: 5, completed: 2, amountPaise: 1000));
        Assert.True(saved.IsSuccess, saved.Error?.Message);

        var day = await f.Day(1, Day1);
        foreach (var id in Parts)
            Assert.Equal(new Balances(0, 0, 0), day.Openings.Single(x => x.ServiceId == id).Opening);
        Assert.Equal(MonitoringRules.ServiceCount, day.Setup.Balances.Count);
        Assert.Equal(3, (await Services(f, new PeriodFilter(Day1, Day1))).Single(x => x.ServiceId == 26).Pending);
    }

    [Fact]
    public async Task TheFourPartsKeepTheirOwnPendingOnTheSameDay()
    {
        await using var f = await Fixture.Create();
        await f.Save(1, Input(26, Day1, received: 5, completed: 1));
        await f.Save(1, Input(27, Day1, received: 2, completed: 2));
        await f.Save(1, Input(28, Day1, received: 4, completed: 0));

        var filter = new PeriodFilter(Day1, Day1, f.OfficeId(1));
        var rows = await Services(f, filter);

        Assert.Equal(new long[] { 4, 0, 4, 0 }, Parts.Select(id => rows.Single(x => x.ServiceId == id).Pending));
        Assert.Equal(rows.Sum(x => x.Pending), Assert.Single(await Anchals(f, filter)).Pending);
    }

    [Fact]
    public async Task ADataCorrectionAndItsOwnServiceReportingAreKeptApart()
    {
        await using var f = await Fixture.Create();
        // Holding application reporting (1) and data correction for a holding (26), same office, same day.
        await f.Save(1, Input(1, Day1, received: 10, completed: 3, amountPaise: 500));
        await f.Save(1, Input(26, Day1, received: 5, completed: 1, amountPaise: 200));

        var rows = await Services(f, new PeriodFilter(Day1, Day1, f.OfficeId(1)));
        var reporting = rows.Single(x => x.ServiceId == 1);
        var correction = rows.Single(x => x.ServiceId == 26);

        Assert.Equal((10, 3, 7, 500), (reporting.Received, reporting.Completed, reporting.Pending, reporting.AmountPaise));
        Assert.Equal((5, 1, 4, 200), (correction.Received, correction.Completed, correction.Pending, correction.AmountPaise));
    }

    [Fact]
    public async Task AFilingAgainstTheHeadingIsRefused()
    {
        await using var f = await Fixture.Create();

        var refused = await f.TrySave(1, Input(7, Day1, received: 1));

        Assert.False(refused.IsSuccess);
        Assert.Equal(422, refused.Status);
        Assert.True(refused.Error!.FieldErrors!.ContainsKey("serviceId"));
    }

    [Fact]
    public async Task ASkippedPartIsNotFiledAndIsNotZero()
    {
        await using var f = await Fixture.Create();
        await f.Save(1, Input(26, Day1, received: 5, completed: 2));

        var filed = (await f.Day(1, Day1)).Entries.Where(x => Parts.Contains(x.Input.ServiceId)).ToArray();
        var rows = await Services(f, new PeriodFilter(Day1, Day3, f.OfficeId(1)));
        var anchal = Assert.Single(await Anchals(f, new PeriodFilter(Day1, Day3, f.OfficeId(1))));

        Assert.Equal(26, Assert.Single(filed).Input.ServiceId);
        foreach (var id in new[] { 27, 28, 29 })
        {
            var row = rows.Single(x => x.ServiceId == id);
            Assert.Equal((0L, 0L, 0L, 0L), (row.Received, row.Completed, row.Pending, row.AmountPaise));
        }
        Assert.Equal(3L * 15, anchal.Expected);
        Assert.Equal(1, anchal.Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFourPartsAddUpAcrossTheThreeRollUps(bool oneAnchal)
    {
        await using var f = await Fixture.Create();
        await f.Save(1, Input(26, Day1, received: 5, completed: 2, amountPaise: 10000));
        await f.Save(1, Input(27, Day1, received: 3, completed: 3, amountPaise: 2500));
        await f.Save(1, Input(28, Day2, received: 7, completed: 1, amountPaise: 400));
        await f.Save(1, Input(29, Day2, received: 2, completed: 0, amountPaise: 0));
        await f.Save(2, Input(26, Day2, received: 4, completed: 4, amountPaise: 900));
        await f.Save(2, Input(29, Day1, received: 6, completed: 5, amountPaise: 1200));
        var filter = new PeriodFilter(Day1, Day3, oneAnchal ? f.OfficeId(1) : null);

        var services = await Services(f, filter);
        var days = await Days(f, filter);
        var anchals = await Anchals(f, filter);
        var queue = services.Where(x => MonitoringRules.MovesPendingBalance(x.ServiceId)).ToArray();

        Assert.True(anchals.Sum(x => x.Received) > 0);
        Assert.Equal(anchals.Sum(x => x.Received), queue.Sum(x => x.Received));
        Assert.Equal(anchals.Sum(x => x.Completed), queue.Sum(x => x.Completed));
        Assert.Equal(anchals.Sum(x => x.Pending), services.Sum(x => x.Pending));
        Assert.Equal(anchals.Sum(x => x.AmountPaise), services.Sum(x => x.AmountPaise));
        Assert.Equal(anchals.Sum(x => x.Received), days.Sum(x => x.Received));
        Assert.Equal(anchals.Sum(x => x.Completed), days.Sum(x => x.Completed));
        Assert.Equal(anchals.Sum(x => x.AmountPaise), days.Sum(x => x.AmountPaise));
    }

    [Fact]
    public async Task AnOldDataCorrectionEntryAddsNothingToAnyFigure()
    {
        await using var f = await Fixture.Create();
        await f.Save(1, Input(26, Day1, received: 5, completed: 2, amountPaise: 700));
        var filter = new PeriodFilter(Day1, Day3, f.OfficeId(1));
        var before = Assert.Single(await Anchals(f, filter));

        f.SeedPreCutover(1, Input(7, Day1, received: 9, completed: 1, amountPaise: 500));
        await f.Db.SaveChangesAsync();

        var after = Assert.Single(await Anchals(f, filter));
        Assert.DoesNotContain(await Services(f, filter), x => x.ServiceId == 7);
        Assert.Equal((before.Received, before.Completed, before.Pending, before.AmountPaise, before.Submitted, before.Expected),
            (after.Received, after.Completed, after.Pending, after.AmountPaise, after.Submitted, after.Expected));
        Assert.Equal(3L * 15, after.Expected);
        Assert.Equal(1, after.Submitted);

        // Control: the same kind of seeded entry for a part is read, so the service-7 one above was loaded and ignored.
        f.SeedPreCutover(1, Input(26, Day2, received: 4));
        await f.Db.SaveChangesAsync();
        var control = Assert.Single(await Anchals(f, filter));
        Assert.Equal(before.Received + 4, control.Received);
        Assert.Equal(2, control.Submitted);
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public CommissionerMonitoringDbContext Db { get; } = new(new DbContextOptionsBuilder<CommissionerMonitoringDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        private readonly Guid[] offices = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid[] users = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid commissioner = Guid.NewGuid();
        private int requests;
        public MonitoringService Service => new(Db, new Clock());
        public ClaimsPrincipal Commissioner => PrincipalFor(commissioner, null);
        /// Anchal numbers here are 1 and 2.
        public Guid OfficeId(int number) => offices[number - 1];
        public ClaimsPrincipal Office(int number) => PrincipalFor(users[number - 1], offices[number - 1]);

        private static ClaimsPrincipal PrincipalFor(Guid id, Guid? officeId)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, id.ToString()),
                new(MonitoringPolicies.UserIdClaim, id.ToString()),
                new(MonitoringPolicies.ScopeClaim, MonitoringPolicies.ScopeValue),
                new(MonitoringPolicies.RoleClaim, officeId.HasValue ? MonitoringPolicies.OfficeRole : MonitoringPolicies.CommissionerRole) };
            if (officeId.HasValue) claims.Add(new(MonitoringPolicies.OfficeIdClaim, officeId.ToString()!));
            return new(new ClaimsIdentity(claims, MonitoringPolicies.AuthenticationScheme));
        }

        public async Task Save(int office, EntryInput input)
        {
            var saved = await Service.SaveEntryAsync(Office(office), new($"entry-request-{++requests}", null, "backdate", input, "Late"));
            Assert.True(saved.IsSuccess, saved.Error?.Message);
        }

        public async Task<MonitoringResult<EntryDto>> TrySave(int office, EntryInput input) =>
            await Service.SaveEntryAsync(Office(office), new($"entry-request-{++requests}", null, "backdate", input, "Late"));

        public async Task<EntriesDto> Day(int office, DateOnly date)
        {
            var read = await Service.GetEntriesAsync(Office(office), "backdate", date);
            Assert.True(read.IsSuccess, read.Error?.Message);
            return read.Value!.Data;
        }

        public Guid SeedPreCutover(int office, EntryInput input) =>
            PreCutoverEntries.Add(Db, offices[office - 1], users[office - 1], input, new Clock().GetUtcNow());

        private async Task AddOfficesUsersAndCatalog()
        {
            for (var i = 0; i < offices.Length; i++)
            {
                Db.Offices.Add(new MonitoringOffice { Id = offices[i], Code = $"anchal{i + 1}", Name = $"Anchal {i + 1}" });
                Db.Users.Add(new MonitoringUser { Id = users[i], LoginName = $"anchal{i + 1}", Role = MonitoringPolicies.OfficeRole });
                Db.UserOffices.Add(new MonitoringUserOffice { UserId = users[i], OfficeId = offices[i] });
            }
            Db.Users.Add(new MonitoringUser { Id = commissioner, LoginName = "commissioner", Role = MonitoringPolicies.CommissionerRole });
            Db.CatalogItems.AddRange(Enumerable.Range(1, MonitoringRules.ServiceCount).Select(x => new MonitoringCatalogItem {
                Id = Guid.NewGuid(), Key = x.ToString(), Name = $"Service {x}", Kind = MonitoringActivityKind.Service, SortOrder = x }));
            await Db.SaveChangesAsync();
        }

        // A legacy office: openings stored for ids 1 to upTo only, as every office set up before the later parts existed
        // (25 before the data correction parts, 29 before the lodge, hostel and banquet hall parts).
        public static async Task<Fixture> CreateLegacy(int upTo = 25)
        {
            var f = new Fixture();
            await f.AddOfficesUsersAndCatalog();
            for (var i = 0; i < f.offices.Length; i++)
            {
                var setup = new MonitoringOfficeSetup { Id = Guid.NewGuid(), OfficeId = f.offices[i], LockedByUserId = f.users[i],
                    EffectiveDate = Day1, LockedAt = DateTimeOffset.Parse("2026-10-01T00:00:00Z") };
                foreach (var id in Enumerable.Range(1, upTo))
                    foreach (var kind in new[] { MonitoringActivityKind.Service, MonitoringActivityKind.Complaint, MonitoringActivityKind.FieldTask })
                        setup.OpeningBalances.Add(new MonitoringOpeningBalance { Id = Guid.NewGuid(), OfficeSetupId = setup.Id,
                            Kind = kind, ItemKey = id.ToString(), Count = 0 });
                f.Db.OfficeSetups.Add(setup);
            }
            await f.Db.SaveChangesAsync();
            return f;
        }

        public static async Task<Fixture> Create(Func<int, long>? opening = null)
        {
            var f = new Fixture();
            await f.AddOfficesUsersAndCatalog();
            for (var i = 0; i < f.offices.Length; i++)
            {
                var setup = await f.Service.SaveSetupAsync(f.Office(i + 1), new($"setup-request-{i}", null, Day1,
                    Enumerable.Range(1, MonitoringRules.ServiceCount).Select(x => new OpeningBalanceDto(x, new(opening?.Invoke(x) ?? 0, 0, 0))).ToArray()));
                Assert.True(setup.IsSuccess, setup.Error?.Message);
            }
            return f;
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    internal sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-10-05T18:30:00Z");
    }
}
