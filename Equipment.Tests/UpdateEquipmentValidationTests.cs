using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Model.ValueObjects;
using Xunit;
using EquipmentAggregate = OsitoPolar.EquipmentService.Domain.Model.Aggregates.Equipment;

namespace Equipment.Tests;

public class UpdateEquipmentValidationTests
{
    private static EquipmentAggregate New(string ownerType = "Owner") =>
        new(new CreateEquipmentCommand("U", "Freezer", "M", "K", "SN", "C", 1m, "t",
            -18m, -18m, -20m, -16m, "L", "A", 0, 0, 1m, "kw", 1m, 1, ownerType, "Owned", ""));

    private static UpdateEquipmentCommand Cmd(
        string name = "Unit", string type = "Freezer", string? model = "M", string? manufacturer = "K",
        string serial = "SN", string code = "C", decimal cost = 1m, string? details = "t",
        decimal current = 99m, decimal set = -18m, decimal min = -20m, decimal max = -16m,
        string? locName = "L", string? locAddr = "A", decimal lat = 0, decimal lon = 0,
        decimal energy = 1m, string? unit = "kw", decimal avg = 1m, string ownership = "Owned", string? notes = "n") =>
        new(0, name, type, model!, manufacturer!, serial, code, cost, details!, current, set, min, max,
            locName!, locAddr!, lat, lon, energy, unit!, avg, ownership, notes!);

    [Theory]
    [InlineData("1")]
    [InlineData("99")]
    [InlineData("")]
    [InlineData("Toaster")]
    [InlineData(null)]
    public void RejectsInvalidType(string? type)
    {
        var e = New();
        Assert.Throws<ArgumentException>(() => e.Handle(Cmd(type: type!)));
        Assert.Equal(EEquipmentType.Freezer, e.Type);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("7")]
    [InlineData("Borrowed")]
    [InlineData(null)]
    public void RejectsInvalidOwnership(string? o) =>
        Assert.Throws<ArgumentException>(() => New().Handle(Cmd(ownership: o!)));

    [Fact]
    public void AcceptsEnumNamesCaseInsensitive()
    {
        var e = New();
        e.Handle(Cmd(type: "coldroom", ownership: "OWNED"));
        Assert.Equal(EEquipmentType.ColdRoom, e.Type);
    }

    [Fact]
    public void NullOptionalStrings_NormalizeToEmpty()
    {
        var e = New();
        e.Handle(Cmd(model: null, manufacturer: null, details: null, locName: null, locAddr: null, unit: null, notes: null));
        Assert.Equal("", e.Model);
        Assert.Equal("", e.Manufacturer);
        Assert.Equal("", e.TechnicalDetails);
        Assert.Equal("", e.Notes);
        Assert.Equal("", e.Location.Name);
        Assert.Equal("", e.Location.Address);
        Assert.Equal("kw", e.EnergyConsumption.Unit); // blank unit keeps the stored one
    }

    [Fact]
    public void Name_IsTrimmed_AndCappedAt100()
    {
        var e = New();
        e.Handle(Cmd(name: "  Unit  ", model: "  M2 "));
        Assert.Equal("Unit", e.Name);
        Assert.Equal("M2", e.Model);
        Assert.Throws<ArgumentException>(() => e.Handle(Cmd(name: new string('x', 101))));
        e.Handle(Cmd(name: new string('x', 100)));
    }

    [Fact]
    public void CurrentTemperature_InBody_IsIgnored()
    {
        var e = New();
        e.RecordCurrentTemperature(-17m);
        e.Handle(Cmd(current: 42m));
        Assert.Equal(-17m, e.CurrentTemperature);
    }

    [Theory]
    [InlineData(-50.1, -18, -20, -16, 0, 0, 1, 1, 1)]
    [InlineData(50.1, -18, -20, -16, 0, 0, 1, 1, 1)]
    [InlineData(-18, -51, -16, 0, 0, 0, 1, 1, 1)]
    [InlineData(-18, -20, 51, 0, 0, 0, 1, 1, 1)]
    [InlineData(-18, -20, -16, 90.1, 0, 0, 1, 1, 1)]
    [InlineData(-18, -20, -16, -90.1, 0, 0, 1, 1, 1)]
    [InlineData(-18, -20, -16, 0, 180.1, 0, 1, 1, 1)]
    [InlineData(-18, -20, -16, 0, -180.1, 0, 1, 1, 1)]
    [InlineData(-18, -20, -16, 0, 0, -1, 1, 1, 1)]
    [InlineData(-18, -20, -16, 0, 0, 0, -1, 1, 1)]
    [InlineData(-18, -20, -16, 0, 0, 0, 1, -1, 1)]
    public void RejectsOutOfRange(double set, double min, double max, double lat, double lon, double cost, double energy, double avg, double _)
    {
        var e = New();
        Assert.Throws<ArgumentException>(() => e.Handle(Cmd(set: (decimal)set, min: (decimal)min, max: (decimal)max,
            lat: (decimal)lat, lon: (decimal)lon, cost: (decimal)cost, energy: (decimal)energy, avg: (decimal)avg)));
    }

    [Fact]
    public void AcceptsBoundaryValues()
    {
        var e = New();
        e.Handle(Cmd(set: -50, min: -50, max: 50, lat: -90, lon: 180, cost: 0, energy: 0, avg: 0));
        Assert.Equal(-50m, e.SetTemperature);
    }

    [Fact]
    public void ChangingOwnership_WhileRented_IsRefused()
    {
        var e = New("Provider");
        e.PublishForRent(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), 10m, 1);
        Assert.True(e.RentalInfo!.IsActive());
        var before = e.OwnershipType;
        var other = before == EOwnershipType.Leased ? "Owned" : "Leased";
        Assert.Throws<InvalidOperationException>(() => e.Handle(Cmd(ownership: other)));
        Assert.Equal(before, e.OwnershipType);
        e.Handle(Cmd(ownership: before.ToString())); // unchanged ownership is fine
    }
}
