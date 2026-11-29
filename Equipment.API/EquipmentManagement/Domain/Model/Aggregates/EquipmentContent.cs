using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Model.ValueObjects;

namespace OsitoPolar.EquipmentService.Domain.Model.Aggregates;

public partial class Equipment
{
    public void Handle(UpdateEquipmentCommand command)
    {
        if (command.EquipmentId != Id) return;

        var name = (command.Name ?? string.Empty).Trim();
        if (name.Length == 0)
            throw new ArgumentException("Equipment name is required.");
        if (name.Length > 100)
            throw new ArgumentException("Equipment name cannot exceed 100 characters.");
        if (string.IsNullOrWhiteSpace(command.SerialNumber))
            throw new ArgumentException("Serial number is required.");
        if (string.IsNullOrWhiteSpace(command.Code))
            throw new ArgumentException("Equipment code is required.");

        var type = ParseDefined<EEquipmentType>(command.Type, "equipment type");
        var ownership = ParseDefined<EOwnershipType>(command.OwnershipType, "ownership type");

        if (command.Cost < 0)
            throw new ArgumentException("Cost cannot be negative.");
        if (command.SetTemperature is < -50m or > 50m)
            throw new ArgumentException("The set temperature must be between -50 and 50.");
        if (command.OptimalTemperatureMin is < -50m or > 50m || command.OptimalTemperatureMax is < -50m or > 50m)
            throw new ArgumentException("The optimal temperature range must be between -50 and 50.");
        if (command.OptimalTemperatureMin >= command.OptimalTemperatureMax)
            throw new ArgumentException("The optimal minimum temperature must be lower than the maximum.");
        if (command.LocationLatitude is < -90m or > 90m)
            throw new ArgumentException("Latitude must be between -90 and 90.");
        if (command.LocationLongitude is < -180m or > 180m)
            throw new ArgumentException("Longitude must be between -180 and 180.");
        if (command.EnergyConsumptionCurrent < 0 || command.EnergyConsumptionAverage < 0)
            throw new ArgumentException("Energy consumption values cannot be negative.");

        if (ownership != OwnershipType && RentalInfo is { } rental && rental.IsActive())
            throw new InvalidOperationException("Ownership type cannot be changed while the equipment is rented.");

        // A blank unit keeps the stored one (EnergyConsumption requires a non-empty unit).
        var unit = Clean(command.EnergyConsumptionUnit);
        if (unit.Length == 0) unit = EnergyConsumption.Unit;

        // CurrentTemperature from the payload is ignored on purpose: telemetry owns it.
        Name = name;
        Type = type;
        Model = Clean(command.Model);
        Manufacturer = Clean(command.Manufacturer);
        SerialNumber = command.SerialNumber;
        Code = command.Code;
        Cost = command.Cost;
        TechnicalDetails = Clean(command.TechnicalDetails);
        SetTemperature = command.SetTemperature;
        OptimalTemperatureMin = command.OptimalTemperatureMin;
        OptimalTemperatureMax = command.OptimalTemperatureMax;
        Location = new Entities.Location(Clean(command.LocationName), Clean(command.LocationAddress),
            command.LocationLatitude, command.LocationLongitude);
        EnergyConsumption = new Entities.EnergyConsumption(command.EnergyConsumptionCurrent, unit,
            command.EnergyConsumptionAverage);
        OwnershipType = ownership;
        Notes = Clean(command.Notes);
    }

    private static string Clean(string? value) => (value ?? string.Empty).Trim();

    private static T ParseDefined<T>(string? value, string label) where T : struct, Enum
    {
        // Names only: Enum.TryParse also accepts numeric strings ("1"), which must not map to a member.
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || char.IsDigit(text[0]) || text[0] is '-' or '+'
            || !Enum.TryParse<T>(text, true, out var parsed) || !Enum.IsDefined(parsed))
            throw new ArgumentException($"Invalid {label}: '{value}'.");
        return parsed;
    }

    public void UpdateTemperature(decimal newTemperature)
    {
        if (!IsPoweredOn)
            throw new InvalidOperationException("Cannot update temperature when equipment is powered off");

        SetTemperature = newTemperature;
    }

    /// <summary>Stores the measured temperature (the set point is untouched).</summary>
    public void RecordCurrentTemperature(decimal measured)
    {
        CurrentTemperature = measured;
    }

    /// <summary>
    /// Applies a telemetry sample only when it is newer than the last applied one (idempotent, order-safe).
    /// Returns false when the sample was ignored.
    /// </summary>
    public bool ApplyObservedTemperature(decimal measured, DateTime observedAtUtc)
    {
        if (LastReadingAt is { } last && observedAtUtc <= last) return false;
        CurrentTemperature = measured;
        LastReadingAt = observedAtUtc;
        return true;
    }

    public void UpdatePowerState(bool isPoweredOn)
    {
        IsPoweredOn = isPoweredOn;
        
        if (!isPoweredOn)
        {
            Status = EEquipmentStatus.Inactive;
        }
        else if (Status == EEquipmentStatus.Inactive)
        {
            Status = EEquipmentStatus.Active;
        }
    }

    public void UpdateLocation(string locationName, string locationAddress, decimal latitude, decimal longitude)
    {
        Location.UpdateLocation(locationName, locationAddress, latitude, longitude);
    }

    public void UpdateStatus(EEquipmentStatus newStatus)
    {
        Status = newStatus;
    }

    public string GetTemperatureStatus()
    {
        if (CurrentTemperature < OptimalTemperatureMin || CurrentTemperature > OptimalTemperatureMax)
        {
            var minDiff = Math.Abs(CurrentTemperature - OptimalTemperatureMin);
            var maxDiff = Math.Abs(CurrentTemperature - OptimalTemperatureMax);
            var threshold = (OptimalTemperatureMax - OptimalTemperatureMin) * 0.2m;

            if (minDiff > threshold || maxDiff > threshold)
                return "critical";
            
            return "warning";
        }
        return "normal";
    }

    public string GetStatusColor()
    {
        return GetTemperatureStatus() switch
        {
            "critical" => "#FF5252",
            "warning" => "#FFC107",
            _ => "#4CAF50"
        };
    }

    public string GetTypeDisplay()
    {
        return Type switch
        {
            EEquipmentType.Freezer => "Freezer",
            EEquipmentType.ColdRoom => "Cold Room",
            EEquipmentType.Refrigerator => "Refrigerator",
            _ => Type.ToString()
        };
    }

    public void Handle(UpdateEquipmentTemperatureCommand command)
    {
        if (command.EquipmentId == Id)
            UpdateTemperature(command.NewTemperature);
    }

    public void Handle(UpdateEquipmentPowerStateCommand command)
    {
        if (command.EquipmentId == Id)
            UpdatePowerState(command.IsPoweredOn);
    }

    public void Handle(UpdateEquipmentLocationCommand command)
    {
        if (command.EquipmentId == Id)
            UpdateLocation(command.LocationName, command.LocationAddress,
                          command.Latitude, command.Longitude);
    }

    // ========== RENTAL EQUIPMENT METHODS ==========

    /// <summary>
    /// Provider publishes equipment for rent in the marketplace (without specific dates - available immediately)
    /// </summary>
    public void PublishForRent(decimal monthlyFee, int providerId)
    {
        if (OwnerType != "Provider")
            throw new InvalidOperationException("Only providers can publish equipment for rent");

        if (RentalInfo != null && RentalInfo.IsActive())
            throw new InvalidOperationException("Equipment is currently rented and cannot be published");

        if (monthlyFee <= 0)
            throw new ArgumentException("Monthly fee must be positive");

        // Use constructor without dates - equipment is available for rent immediately
        RentalInfo = new Entities.RentalInfo(monthlyFee, providerId);
    }

    /// <summary>
    /// Provider publishes equipment for rent in the marketplace with specific availability period
    /// </summary>
    public void PublishForRent(DateTimeOffset startDate, DateTimeOffset endDate, decimal monthlyFee, int providerId)
    {
        if (OwnerType != "Provider")
            throw new InvalidOperationException("Only providers can publish equipment for rent");

        if (RentalInfo != null && RentalInfo.IsActive())
            throw new InvalidOperationException("Equipment is currently rented and cannot be published");

        if (startDate >= endDate)
            throw new ArgumentException("Start date must be before end date");

        if (monthlyFee <= 0)
            throw new ArgumentException("Monthly fee must be positive");

        RentalInfo = new Entities.RentalInfo(startDate, endDate, monthlyFee, providerId);
        OwnershipType = EOwnershipType.Rented;
    }

    /// <summary>
    /// Provider removes equipment from rental marketplace
    /// </summary>
    public void UnpublishFromRent()
    {
        if (RentalInfo == null)
            throw new InvalidOperationException("Equipment is not published for rent");

        if (OwnerType == "Owner")
            throw new InvalidOperationException("Cannot unpublish equipment that is currently rented by an owner");

        RentalInfo = null;
        OwnershipType = EOwnershipType.Owned;
    }

    /// <summary>
    /// Assign rental to an owner after successful payment
    /// </summary>
    public void AssignRental(int ownerId)
    {
        if (RentalInfo == null)
            throw new InvalidOperationException("Equipment is not available for rent");

        if (!RentalInfo.IsActive())
            throw new InvalidOperationException("Rental period is not active");

        if (OwnerType == "Owner")
            throw new InvalidOperationException("Equipment is already rented");

        OwnerId = ownerId;
        OwnerType = "Owner";
    }

    /// <summary>
    /// Return equipment to provider after rental period ends
    /// </summary>
    public void ReturnFromRental(int providerId)
    {
        if (RentalInfo == null)
            throw new InvalidOperationException("Equipment does not have rental information");

        if (OwnerType != "Owner")
            throw new InvalidOperationException("Equipment is not currently rented by an owner");

        OwnerId = providerId;
        OwnerType = "Provider";
        RentalInfo = null;
        OwnershipType = EOwnershipType.Owned;
    }

    /// <summary>
    /// Transfer equipment ownership permanently after successful payment
    /// This is used for rent-to-own or direct purchase scenarios
    /// </summary>
    public void TransferOwnership(int newOwnerId, string newOwnerType)
    {
        if (string.IsNullOrWhiteSpace(newOwnerType))
            throw new ArgumentException("Owner type cannot be empty");

        if (newOwnerType != "Owner" && newOwnerType != "Provider")
            throw new ArgumentException("Owner type must be either 'Owner' or 'Provider'");

        // Transfer ownership
        OwnerId = newOwnerId;
        OwnerType = newOwnerType;

        // Clear rental information and mark as owned
        RentalInfo = null;
        OwnershipType = EOwnershipType.Owned;
    }
}
