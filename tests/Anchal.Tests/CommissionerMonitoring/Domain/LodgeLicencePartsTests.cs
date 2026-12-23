using System.Text.Json;
using Anchal.Domain.CommissionerMonitoring.Rules;
using Xunit;

namespace Anchal.Tests.CommissionerMonitoring.Domain;

/// Service 24 became a heading: the daily entry reports its three parts (30 lodge, 31 hostel, 32 banquet hall),
/// not the heading itself. The parts are queue-only (counter shape): received and completed, no amount.
public sealed class LodgeLicencePartsTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static readonly int[] Parts = [30, 31, 32];

    private static EntryInput Entry(int serviceId) =>
        new(serviceId, Today, "Ward 24", 0, 0, 0, 0, 0, 0, 0, 0, null, "");

    [Fact]
    public void BothHeadingsAreListed() =>
        Assert.Equal(new[] { 7, 24 }, MonitoringRules.GroupHeadings.Order().ToArray());

    [Theory]
    [InlineData(30)] [InlineData(31)] [InlineData(32)]
    public void EachPartTakesTheCounterShapeAndIsAccepted(int serviceId)
    {
        Assert.Equal(MonitoringFormShape.Counter, MonitoringRules.FormShape(serviceId));
        Assert.Equal(new[] { "received", "completed" }, MonitoringRules.CollectedFields(serviceId));
        Assert.False(MonitoringRules.Collects(serviceId, "amountPaise"));
        Assert.True(MonitoringRules.MovesPendingBalance(serviceId));
        Assert.True(MonitoringRules.DailyEntryCollects(serviceId));
        MonitoringRules.ValidateEntry(Entry(serviceId) with { Received = 3, Completed = 1 }, Today);
    }

    [Theory]
    [InlineData(30)] [InlineData(31)] [InlineData(32)]
    public void ACompletedCountAboveWhatWasPendingIsRefusedOnTheCompletedFieldAlone(int serviceId)
    {
        var error = Assert.Throws<MonitoringRuleException>(
            () => MonitoringRules.Derive(new Balances(2, 0, 0), [Entry(serviceId) with { Received = 2, Completed = 5 }]));

        Assert.Equal(new[] { "completed" }, error.Error.FieldErrors!.Keys);
    }

    [Fact]
    public void AFilingAgainstTheHeadingIsRefusedOnTheServiceAlone()
    {
        var error = Assert.Throws<MonitoringRuleException>(
            () => MonitoringRules.ValidateEntry(Entry(24) with { Received = 5, Completed = 2 }, Today));

        Assert.Equal(422, error.Status);
        var only = Assert.Single(error.Error.FieldErrors!);
        Assert.Equal("serviceId", only.Key);
        Assert.Equal("This service is not reported on the daily entry", only.Value);
    }

    [Fact]
    public void TheHeadingIsNotCollectedAndItsPartsAre()
    {
        Assert.False(MonitoringRules.DailyEntryCollects(24));
        Assert.All(Parts, id => Assert.True(MonitoringRules.DailyEntryCollects(id)));
    }

    [Fact]
    public void FifteenServicesAreCollectedAndTheCountIsDerived()
    {
        var collected = Enumerable.Range(1, MonitoringRules.ServiceCount)
            .Where(MonitoringRules.DailyEntryCollects).ToArray();

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 11, 12, 26, 27, 28, 29, 30, 31, 32 }, collected);
        Assert.Equal(15, collected.Length);
        Assert.Equal(15, MonitoringRules.DailyEntryServiceCount);
    }

    [Fact]
    public void TheHeadingKeepsItsCounterShapeSoItsOldEntriesStayReadable() =>
        Assert.Equal(MonitoringFormShape.Counter, MonitoringRules.FormShape(24));

    [Fact]
    public void ThePartsAndTheHeadingMatchTheGoldenTwinFixture()
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shape-twin.fixture.json")));
        var root = doc.RootElement;

        Assert.Equal(new[] { 7, 24 }, root.GetProperty("groupHeadings").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        foreach (var id in Parts)
        {
            var shape = root.GetProperty("shapes").GetProperty(id.ToString());
            Assert.Equal("counter", shape.GetProperty("shape").GetString());
            Assert.Equal(new[] { "received", "completed" },
                shape.GetProperty("collected").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Equal(MonitoringRules.MovesPendingBalance(id), shape.GetProperty("movesPendingBalance").GetBoolean());
        }
    }
}
