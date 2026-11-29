using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Interfaces.REST.Resources;

namespace OsitoPolar.EquipmentService.Interfaces.REST.Transform;

public static class UpdateEquipmentCommandFromResourceAssembler
{
    public static UpdateEquipmentCommand ToCommandFromResource(int equipmentId, UpdateEquipmentResource resource)
    {
        return new UpdateEquipmentCommand(
            equipmentId,
            resource.Name,
            resource.Type,
            resource.Model,
            resource.Manufacturer,
            resource.SerialNumber,
            resource.Code,
            resource.Cost,
            resource.TechnicalDetails,
            resource.CurrentTemperature,
            resource.SetTemperature,
            resource.OptimalTemperatureMin,
            resource.OptimalTemperatureMax,
            resource.LocationName,
            resource.LocationAddress,
            resource.LocationLatitude,
            resource.LocationLongitude,
            resource.EnergyConsumptionCurrent,
            resource.EnergyConsumptionUnit,
            resource.EnergyConsumptionAverage,
            resource.OwnershipType,
            resource.Notes
        );
    }
}
