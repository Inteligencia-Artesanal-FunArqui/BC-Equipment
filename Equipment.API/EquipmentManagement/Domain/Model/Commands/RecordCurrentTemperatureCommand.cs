namespace OsitoPolar.EquipmentService.Domain.Model.Commands;

/// <summary>
/// Sets the measured (current) temperature from a telemetry reading. ObservedAt (UTC) is the sample time;
/// when present the value is applied only if it is newer than the last applied reading.
/// </summary>
public record RecordCurrentTemperatureCommand(int EquipmentId, decimal Temperature, DateTime? ObservedAt = null);
