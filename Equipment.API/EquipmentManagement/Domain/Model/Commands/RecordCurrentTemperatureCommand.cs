namespace OsitoPolar.EquipmentService.Domain.Model.Commands;

/// <summary>Sets the measured (current) temperature from a fresh telemetry reading.</summary>
public record RecordCurrentTemperatureCommand(int EquipmentId, decimal Temperature);
