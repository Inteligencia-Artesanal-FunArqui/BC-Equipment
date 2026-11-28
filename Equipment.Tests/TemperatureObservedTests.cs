using OsitoPolar.EquipmentService.Application.Internal.ReadingServices;
using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.Shared.Events.Events;
using Xunit;
using EquipmentAggregate = OsitoPolar.EquipmentService.Domain.Model.Aggregates.Equipment;

namespace Equipment.Tests;

public class TemperatureObservedTests
{
    private static readonly DateTime T0 = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);
    private sealed class Clock(DateTime now) : TimeProvider { public override DateTimeOffset GetUtcNow() => new(now, TimeSpan.Zero); }

    private static EquipmentAggregate NewEquipment() =>
        new(new CreateEquipmentCommand("U", "Freezer", "M", "K", "SN", "C", 1m, "t",
            -18m, -18m, -20m, -16m, "L", "A", 0, 0, 1m, "kw", 1m, 1, "Owner", "Owned", ""));

    [Fact]
    public void Aggregate_AppliesFirstObservation_AndNewerOnes()
    {
        var e = NewEquipment();
        Assert.Null(e.LastReadingAt);
        Assert.True(e.ApplyObservedTemperature(-15m, T0));
        Assert.True(e.ApplyObservedTemperature(-14m, T0.AddMinutes(1)));
        Assert.Equal(-14m, e.CurrentTemperature);
        Assert.Equal(T0.AddMinutes(1), e.LastReadingAt);
    }

    [Fact]
    public void Aggregate_IgnoresOlderOrEqualObservations()
    {
        var e = NewEquipment();
        e.ApplyObservedTemperature(-14m, T0);
        Assert.False(e.ApplyObservedTemperature(-5m, T0.AddMinutes(-1)));
        Assert.False(e.ApplyObservedTemperature(-5m, T0)); // redelivery of the same event
        Assert.Equal(-14m, e.CurrentTemperature);
    }

    [Fact]
    public async Task Consumer_FreshEvent_SendsCommandWithObservedAt()
    {
        var cmd = new FakeCommands();
        await EquipmentTemperatureObservedConsumer.HandleAsync(cmd,
            new EquipmentTemperatureObserved { EquipmentId = 3, Temperature = -17.5, ObservedAt = T0.AddMinutes(-2) }, new Clock(T0));
        var c = Assert.Single(cmd.Recorded);
        Assert.Equal((3, -17.5m, (DateTime?)T0.AddMinutes(-2)), (c.EquipmentId, c.Temperature, c.ObservedAt));
    }

    [Fact]
    public async Task Consumer_StaleEvent_IsIgnored()
    {
        var cmd = new FakeCommands();
        await EquipmentTemperatureObservedConsumer.HandleAsync(cmd,
            new EquipmentTemperatureObserved { EquipmentId = 3, Temperature = -17.5, ObservedAt = T0.AddHours(-3) }, new Clock(T0));
        Assert.Empty(cmd.Recorded);
    }

    [Fact]
    public async Task Recorder_PassesTheReadingTimestamp_SoTheSameRuleApplies()
    {
        var cmd = new FakeCommands();
        var rec = new EquipmentReadingRecorder(cmd, new FakePublisher(), new Clock(T0));
        await rec.RecordAsync(7, "temperature", -16, "celsius", new DateTimeOffset(T0.AddMinutes(-1), TimeSpan.Zero), null);
        Assert.Equal(T0.AddMinutes(-1), Assert.Single(cmd.Recorded).ObservedAt);
    }
}
