using MassTransit;
using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.Shared.Events.Events;

namespace OsitoPolar.EquipmentService.Application.Internal.ReadingServices;

/// <summary>
/// Keeps CurrentTemperature in step with telemetry ingested directly by Analytics. Idempotent without an inbox table:
/// the aggregate applies a sample only when it is newer than LastReadingAt, so redeliveries and reordering are no-ops.
/// </summary>
public class EquipmentTemperatureObservedConsumer(IEquipmentCommandService commands, TimeProvider clock)
    : IConsumer<EquipmentTemperatureObserved>
{
    // Same rule as the REST path: older samples are history and never become the current value.
    private static readonly TimeSpan FreshWindow = TimeSpan.FromHours(1);

    public Task Consume(ConsumeContext<EquipmentTemperatureObserved> context) =>
        HandleAsync(commands, context.Message, clock);

    public static async Task HandleAsync(IEquipmentCommandService commands, EquipmentTemperatureObserved evt, TimeProvider clock)
    {
        var observedAt = DateTime.SpecifyKind(evt.ObservedAt, DateTimeKind.Utc);
        if (clock.GetUtcNow().UtcDateTime - observedAt > FreshWindow) return;
        await commands.Handle(new RecordCurrentTemperatureCommand(evt.EquipmentId, (decimal)evt.Temperature, observedAt));
    }
}
