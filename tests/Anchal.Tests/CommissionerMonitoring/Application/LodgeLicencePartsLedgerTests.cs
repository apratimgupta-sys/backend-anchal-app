using Xunit;
using Anchal.Application.CommissionerMonitoring.DTOs;
using Anchal.Domain.CommissionerMonitoring;
using Anchal.Domain.CommissionerMonitoring.Rules;

namespace Anchal.Tests.CommissionerMonitoring.Application;

/// Lodge, hostel and banquet hall licence are reported in three parts, 30 to 32, under the heading 24. These hold
/// what that does to the ledger: each part keeps its own pending, an old entry against the heading adds nothing to
/// any figure, and an office set up before the parts existed can file against them.
public sealed class LodgeLicencePartsLedgerTests
{
    private static readonly DateOnly Day1 = new(2026, 10, 1);
    private static readonly DateOnly Day2 = new(2026, 10, 2);
    private static readonly DateOnly Day3 = new(2026, 10, 3);
    private static readonly int[] Parts = [30, 31, 32];

    private static EntryInput Input(int service, DateOnly date, long received = 0, long completed = 0) =>
        new(service, date, "Ward 1", received, completed, 0, 0, 0, 0, 0, 0, null, "");

    private static async Task<IReadOnlyList<ServiceRowDto>> Services(DataCorrectionLinesTests.Fixture f, PeriodFilter filter) =>
        (await f.Service.GetDashboardServicesAsync(f.Commissioner, filter)).Value!.Data.Rows;

    private static async Task<IReadOnlyList<MonitoringRowDto>> Anchals(DataCorrectionLinesTests.Fixture f, PeriodFilter filter) =>
        (await f.Service.GetDashboardAsync(f.Commissioner, filter)).Value!.Data.Rows;

    [Fact]
    public async Task TheThreePartsKeepTheirOwnPendingOnTheSameDay()
    {
        await using var f = await DataCorrectionLinesTests.Fixture.Create();
        await f.Save(1, Input(30, Day1, received: 5, completed: 1));
        await f.Save(1, Input(31, Day1, received: 2, completed: 2));
        await f.Save(1, Input(32, Day1, received: 4, completed: 0));

        var filter = new PeriodFilter(Day1, Day1, f.OfficeId(1));
        var rows = await Services(f, filter);

        Assert.Equal(new long[] { 4, 0, 4 }, Parts.Select(id => rows.Single(x => x.ServiceId == id).Pending));
        Assert.Equal(new long[] { 5, 2, 4 }, Parts.Select(id => rows.Single(x => x.ServiceId == id).Received));
        Assert.Equal(rows.Sum(x => x.Pending), Assert.Single(await Anchals(f, filter)).Pending);
    }

    [Fact]
    public async Task APartCarriesItsPendingToTheNextDayWithoutTouchingTheOthers()
    {
        await using var f = await DataCorrectionLinesTests.Fixture.Create();
        await f.Save(1, Input(30, Day1, received: 5, completed: 1));
        await f.Save(1, Input(31, Day2, received: 3, completed: 1));

        var rows = await Services(f, new PeriodFilter(Day2, Day2, f.OfficeId(1)));

        Assert.Equal(4, rows.Single(x => x.ServiceId == 30).Pending);
        Assert.Equal(2, rows.Single(x => x.ServiceId == 31).Pending);
        Assert.Equal(0, rows.Single(x => x.ServiceId == 32).Pending);
    }

    [Fact]
    public async Task AFilingAgainstTheHeadingIsRefused()
    {
        await using var f = await DataCorrectionLinesTests.Fixture.Create();

        var refused = await f.TrySave(1, Input(24, Day1, received: 1));

        Assert.False(refused.IsSuccess);
        Assert.Equal(422, refused.Status);
        Assert.True(refused.Error!.FieldErrors!.ContainsKey("serviceId"));
    }

    [Fact]
    public async Task AnOldEntryAgainstTheHeadingAddsNothingToAnyFigure()
    {
        await using var f = await DataCorrectionLinesTests.Fixture.Create();
        await f.Save(1, Input(30, Day1, received: 5, completed: 2));
        var filter = new PeriodFilter(Day1, Day3, f.OfficeId(1));
        var before = Assert.Single(await Anchals(f, filter));

        f.SeedPreCutover(1, Input(24, Day1, received: 9, completed: 1));
        await f.Db.SaveChangesAsync();

        var after = Assert.Single(await Anchals(f, filter));
        Assert.DoesNotContain(await Services(f, filter), x => x.ServiceId == 24);
        Assert.Equal((before.Received, before.Completed, before.Pending, before.AmountPaise, before.Submitted, before.Expected),
            (after.Received, after.Completed, after.Pending, after.AmountPaise, after.Submitted, after.Expected));
        Assert.Equal(3L * 15, after.Expected);
        Assert.Equal(1, after.Submitted);

        // Control: the same kind of seeded entry for a part is read, so the service-24 one above was loaded and ignored.
        f.SeedPreCutover(1, Input(31, Day2, received: 4));
        await f.Db.SaveChangesAsync();
        var control = Assert.Single(await Anchals(f, filter));
        Assert.Equal(before.Received + 4, control.Received);
        Assert.Equal(2, control.Submitted);
    }

    [Fact]
    public async Task AnOfficeSetUpBeforeTheThreePartsReadsZeroOpeningAndCanFileAgainstThem()
    {
        await using var f = await DataCorrectionLinesTests.Fixture.CreateLegacy(upTo: 29);

        var saved = await f.TrySave(1, Input(30, Day1, received: 5, completed: 2));
        Assert.True(saved.IsSuccess, saved.Error?.Message);

        var day = await f.Day(1, Day1);
        foreach (var id in Parts)
            Assert.Equal(new Balances(0, 0, 0), day.Openings.Single(x => x.ServiceId == id).Opening);
        Assert.Equal(MonitoringRules.ServiceCount, day.Setup.Balances.Count);
        Assert.Equal(3, (await Services(f, new PeriodFilter(Day1, Day1))).Single(x => x.ServiceId == 30).Pending);
    }
}
