using System.Text.Json;
using Anchal.Domain.CommissionerMonitoring.Rules;
using Xunit;

namespace Anchal.Tests.CommissionerMonitoring.Domain;

/// Service 7 became a heading: the daily entry reports its four parts (26 to 29), not the heading itself.
public sealed class DataCorrectionServicesTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static readonly int[] Parts = [26, 27, 28, 29];

    private static EntryInput Entry(int serviceId) =>
        new(serviceId, Today, "Ward 24", 0, 0, 0, 0, 0, 0, 0, 0, null, "");

    [Fact]
    public void ThereAreThirtyTwoServices() => Assert.Equal(32, MonitoringRules.ServiceCount);

    [Fact]
    public void ServicesSevenAndTwentyFourAreTheHeadings() =>
        Assert.Equal(new[] { 7, 24 }, MonitoringRules.GroupHeadings.Order().ToArray());

    [Fact]
    public void TheDailyEntryCollectsTheFourPartsAndNotTheHeading()
    {
        var collected = Enumerable.Range(1, MonitoringRules.ServiceCount)
            .Where(MonitoringRules.DailyEntryCollects).ToArray();

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 11, 12, 26, 27, 28, 29, 30, 31, 32 }, collected);
        Assert.Equal(15, MonitoringRules.DailyEntryServiceCount);
    }

    [Fact]
    public void AFilingAgainstTheHeadingIsRefusedOnTheServiceAlone()
    {
        var error = Assert.Throws<MonitoringRuleException>(
            () => MonitoringRules.ValidateEntry(Entry(7) with { Received = 5, Completed = 2 }, Today));

        Assert.Equal(422, error.Status);
        var only = Assert.Single(error.Error.FieldErrors!);
        Assert.Equal("serviceId", only.Key);
        Assert.Equal("This service is not reported on the daily entry", only.Value);
    }

    [Theory]
    [InlineData(26)] [InlineData(27)] [InlineData(28)] [InlineData(29)]
    public void EachPartTakesTheCounterShapeWithNoAmountAndIsAccepted(int serviceId)
    {
        Assert.Equal(MonitoringFormShape.Counter, MonitoringRules.FormShape(serviceId));
        Assert.Equal(new[] { "received", "completed" }, MonitoringRules.CollectedFields(serviceId));
        Assert.False(MonitoringRules.Collects(serviceId, "amountPaise"));
        Assert.True(MonitoringRules.MovesPendingBalance(serviceId));
        MonitoringRules.ValidateEntry(Entry(serviceId) with { Received = 3, Completed = 1 }, Today);
    }

    [Fact]
    public void ThirtyThreeIsOutOfRange()
    {
        var error = Assert.Throws<MonitoringRuleException>(() => MonitoringRules.ValidateEntry(Entry(33), Today));
        Assert.Equal("Select a service", error.Error.FieldErrors!["serviceId"]);
    }

    [Fact]
    public void ThePartsAndTheHeadingMatchTheGoldenTwinFixture()
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shape-twin.fixture.json")));
        var root = doc.RootElement;

        Assert.Equal(MonitoringRules.GroupHeadings.Order().ToArray(), root.GetProperty("groupHeadings").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        foreach (var id in Parts)
        {
            var shape = root.GetProperty("shapes").GetProperty(id.ToString());
            Assert.Equal("counter", shape.GetProperty("shape").GetString());
            Assert.Equal(MonitoringRules.MovesPendingBalance(id), shape.GetProperty("movesPendingBalance").GetBoolean());
        }
    }
}
