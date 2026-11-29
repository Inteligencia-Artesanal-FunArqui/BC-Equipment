namespace OsitoPolar.EquipmentService.Interfaces.REST.Resources;

/// <summary>
/// Complete equipment update resource.
/// Ownership is preserved from the authenticated profile and cannot be reassigned by this payload.
/// </summary>
public record UpdateEquipmentResource(
    string Name,
    string Type,
    string Model,
    string Manufacturer,
    string SerialNumber,
    string Code,
    decimal Cost,
    string TechnicalDetails,
    decimal CurrentTemperature,
    decimal SetTemperature,
    decimal OptimalTemperatureMin,
    decimal OptimalTemperatureMax,
    string LocationName,
    string LocationAddress,
    decimal LocationLatitude,
    decimal LocationLongitude,
    decimal EnergyConsumptionCurrent,
    string EnergyConsumptionUnit,
    decimal EnergyConsumptionAverage,
    string OwnershipType,
    string Notes
);
