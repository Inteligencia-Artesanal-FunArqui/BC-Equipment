using System.ComponentModel.DataAnnotations;
using OsitoPolar.EquipmentService.Application.Internal.ReadingServices;
using OsitoPolar.EquipmentService.Domain.Model.Aggregates;
using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.EquipmentService.Interfaces.REST.Resources;
using OsitoPolar.Shared.Events.Events;
using Xunit;
using EquipmentAggregate = OsitoPolar.EquipmentService.Domain.Model.Aggregates.Equipment;

namespace Equipment.Tests;

internal sealed class FakePublisher : IReadingsPublisher
{
    public List<EquipmentReadingsRecorded> Sent = new();
    public bool Fail;
    public Task PublishAsync(EquipmentReadingsRecorded evt, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("bus down");
        Sent.Add(evt);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCommands : IEquipmentCommandService
{
    public List<RecordCurrentTemperatureCommand> Recorded = new();
    public List<UpdateEquipmentCommand> Updated = new();
    public List<UpdateEquipmentTemperatureCommand> TemperatureUpdates = new();
    public List<DeleteEquipmentCommand> Deleted = new();
    public EquipmentAggregate? Target;
    public Task<EquipmentAggregate?> Handle(RecordCurrentTemperatureCommand c) { Recorded.Add(c); return Task.FromResult<EquipmentAggregate?>(null); }
    public Task<EquipmentAggregate?> Handle(CreateEquipmentCommand command) => throw new NotImplementedException();
    public Task<EquipmentAggregate?> Handle(UpdateEquipmentCommand command)
    {
        Updated.Add(command);
        Target?.Handle(command);
        return Task.FromResult(Target);
    }
    public Task<EquipmentAggregate?> Handle(UpdateEquipmentTemperatureCommand command)
    {
        TemperatureUpdates.Add(command);
        Target?.Handle(command);
        return Task.FromResult(Target);
    }
    public Task<EquipmentAggregate?> Handle(UpdateEquipmentPowerStateCommand command) => throw new NotImplementedException();
    public Task<EquipmentAggregate?> Handle(UpdateEquipmentLocationCommand command) => throw new NotImplementedException();
    public Task<bool> Handle(DeleteEquipmentCommand command) { Deleted.Add(command); return Task.FromResult(true); }
    public Task<EquipmentAggregate?> Handle(PublishEquipmentForRentCommand command) => throw new NotImplementedException();
    public Task<EquipmentAggregate?> Handle(UnpublishEquipmentFromRentCommand command) => throw new NotImplementedException();
}


public class ReadingTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    private static (EquipmentReadingRecorder rec, FakeCommands cmd, FakePublisher pub) Build()
    {
        var cmd = new FakeCommands(); var pub = new FakePublisher();
        return (new EquipmentReadingRecorder(cmd, pub, new Clock()), cmd, pub);
    }

    [Fact]
    public async Task Publishes_EventWithNormalizedReading()
    {
        var (rec, _, pub) = Build();
        await rec.RecordAsync(7, "Temperature", -17.5, "celsius", Now.AddMinutes(-2).ToOffset(TimeSpan.FromHours(-5)), "warning");
        var evt = Assert.Single(pub.Sent);
        Assert.Equal(7, evt.EquipmentId);
        var r = Assert.Single(evt.Readings);
        Assert.Equal("temperature", r.Metric);
        Assert.Equal(-17.5, r.Value);
        Assert.Equal(Now.UtcDateTime.AddMinutes(-2), r.Timestamp);
        Assert.Equal("warning", r.Quality);
    }

    [Fact]
    public async Task MissingTimestamp_DefaultsToNow()
    {
        var (rec, _, pub) = Build();
        await rec.RecordAsync(7, "energy", 0.4, "kw", null, null);
        Assert.Equal(Now.UtcDateTime, pub.Sent[0].Readings[0].Timestamp);
    }

    [Fact]
    public async Task FreshTemperature_UpdatesCurrentTemperature_Synchronously()
    {
        var (rec, cmd, _) = Build();
        await rec.RecordAsync(7, "temperature", -17.5, "celsius", Now.AddMinutes(-1), null);
        var c = Assert.Single(cmd.Recorded);
        Assert.Equal((7, -17.5m), (c.EquipmentId, c.Temperature));
    }

    [Fact]
    public async Task StaleTemperature_AndOtherMetrics_DoNotTouchCurrentTemperature()
    {
        var (rec, cmd, pub) = Build();
        await rec.RecordAsync(7, "temperature", -17.5, "celsius", Now.AddHours(-3), null);
        await rec.RecordAsync(7, "energy", 0.5, "kw", Now, null);
        await rec.RecordAsync(7, "door_open", 1, "bool", Now, null);
        Assert.Empty(cmd.Recorded);
        Assert.Equal(3, pub.Sent.Count); // still published for history
    }

    [Theory]
    [InlineData("humidity", 1, 0)]
    [InlineData("temperature", 999, 0)]
    [InlineData("energy", -1, 0)]
    [InlineData("door_open", 5, 0)]
    [InlineData("temperature", -18, 30)] // 30 minutes in the future
    public async Task Invalid_Throws_AndPublishesNothing(string metric, double value, int minutesAhead)
    {
        var (rec, cmd, pub) = Build();
        await Assert.ThrowsAsync<ArgumentException>(() => rec.RecordAsync(7, metric, value, "u", Now.AddMinutes(minutesAhead), null));
        Assert.Empty(pub.Sent);
        Assert.Empty(cmd.Recorded);
    }

    [Fact]
    public async Task PublishFailure_Propagates_SoTheCallerCanRetry()
    {
        var (rec, cmd, pub) = Build();
        pub.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => rec.RecordAsync(7, "temperature", -18, "celsius", Now, null));
        Assert.Empty(cmd.Recorded);
    }

    [Fact]
    public void Aggregate_RecordCurrentTemperature_SetsCurrent_NotSetpoint()
    {
        var e = new EquipmentAggregate(new CreateEquipmentCommand("U", "Freezer", "M", "K", "SN", "C", 1m, "t",
            -18m, -18m, -20m, -16m, "L", "A", 0, 0, 1m, "kw", 1m, 1, "Owner", "Owned", ""));
        e.RecordCurrentTemperature(-15.5m);
        Assert.Equal(-15.5m, e.CurrentTemperature);
        Assert.Equal(-18m, e.SetTemperature);
    }

    [Theory]
    [InlineData("temperature", true)]
    [InlineData("door_open", true)]
    [InlineData("defrost", true)]
    [InlineData("energy", true)]
    [InlineData("humidity", false)]
    public void Resource_AcceptsTheFourMetrics(string type, bool valid)
    {
        var res = new CreateEquipmentReadingResource { Type = type, Value = 1, Unit = "u" };
        Assert.Equal(valid, Validator.TryValidateObject(res, new ValidationContext(res), new List<ValidationResult>(), true));
    }
}
