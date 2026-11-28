using MassTransit;
using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.Shared.Events.Events;

namespace OsitoPolar.EquipmentService.Application.Internal.ReadingServices;

/// <summary>Sends readings to the Analytics time series (event bus).</summary>
public interface IReadingsPublisher
{
    Task PublishAsync(EquipmentReadingsRecorded evt, CancellationToken ct = default);
}

public class MassTransitReadingsPublisher(IPublishEndpoint endpoint) : IReadingsPublisher
{
    public Task PublishAsync(EquipmentReadingsRecorded evt, CancellationToken ct = default) =>
        endpoint.Publish(evt, ct);
}

/// <summary>
/// Accepts a reading: validates it, publishes EquipmentReadingsRecorded (Analytics owns the series)
/// and refreshes CurrentTemperature from fresh temperature readings. Equipment stores no time series.
/// </summary>
public class EquipmentReadingRecorder(IEquipmentCommandService commands, IReadingsPublisher publisher, TimeProvider clock)
{
    private static readonly string[] Metrics = ["temperature", "energy", "door_open", "defrost"];
    private static readonly TimeSpan MaxFuture = TimeSpan.FromMinutes(5);
    // Older temperature readings are history (buffered device data) and must not overwrite the current value.
    private static readonly TimeSpan FreshWindow = TimeSpan.FromHours(1);

    /// <exception cref="ArgumentException">The reading is invalid (mapped to 400 ProblemDetails).</exception>
    public async Task RecordAsync(int equipmentId, string metric, double value, string unit,
        DateTimeOffset? timestamp, string? quality, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var m = (metric ?? string.Empty).Trim().ToLowerInvariant();
        var ts = (timestamp ?? now).ToUniversalTime();
        Validate(m, value, ts, now);

        await publisher.PublishAsync(new EquipmentReadingsRecorded
        {
            EquipmentId = equipmentId,
            RecordedAt = now.UtcDateTime,
            Readings = [new EquipmentReadingItem { Metric = m, Value = value, Unit = unit, Timestamp = ts.UtcDateTime, Quality = quality }]
        }, ct);

        if (m == "temperature" && now - ts <= FreshWindow)
            await commands.Handle(new RecordCurrentTemperatureCommand(equipmentId, (decimal)value, ts.UtcDateTime));
    }

    private static void Validate(string metric, double value, DateTimeOffset ts, DateTimeOffset now)
    {
        if (!Metrics.Contains(metric))
            throw new ArgumentException($"Metric must be one of: {string.Join(", ", Metrics)}.");
        if (double.IsNaN(value) || double.IsInfinity(value))
            throw new ArgumentException("Value must be a finite number.");
        if (ts - now > MaxFuture)
            throw new ArgumentException("Timestamp cannot be more than 5 minutes in the future.");
        switch (metric)
        {
            case "temperature" when value is < -80 or > 150:
                throw new ArgumentException("Temperature must be between -80 and 150.");
            case "energy" when value < 0:
                throw new ArgumentException("Energy cannot be negative.");
            case "door_open" or "defrost" when value is not (0 or 1):
                throw new ArgumentException($"{metric} must be 0 or 1.");
        }
    }
}
