using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using OsitoPolar.EquipmentService.Domain.Model.Aggregates;
using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Model.Queries;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.EquipmentService.Interfaces.REST;
using OsitoPolar.EquipmentService.Interfaces.REST.Resources;
using OsitoPolar.EquipmentService.Shared.Domain.Model;
using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;
using Xunit;
using EquipmentAggregate = OsitoPolar.EquipmentService.Domain.Model.Aggregates.Equipment;

namespace Equipment.Tests;

public class ContractTests
{
    private class Query : IEquipmentQueryService
    {
        public List<EquipmentAggregate> Items = new();
        public Task<EquipmentAggregate?> Handle(GetEquipmentByIdQuery q) => Task.FromResult(Items.FirstOrDefault(e => e.Id == q.EquipmentId));
        public Task<IEnumerable<EquipmentAggregate>> Handle(GetAllEquipmentsQuery q) => Task.FromResult<IEnumerable<EquipmentAggregate>>(Items);
        public Task<IEnumerable<EquipmentAggregate>> Handle(GetEquipmentsByOwnerIdQuery q) => Task.FromResult(Items.Where(e => e.OwnerId == q.OwnerId));
        public Task<IEnumerable<EquipmentAggregate>> Handle(GetEquipmentsByTypeQuery q) => throw new NotImplementedException();
        public Task<IEnumerable<EquipmentAggregate>> Handle(GetEquipmentsByStatusQuery q) => throw new NotImplementedException();
        public Task<IEnumerable<EquipmentAggregate>> Handle(GetAvailableRentalEquipmentQuery q) => Task.FromResult(Items.Where(e => e.RentalInfo != null && e.OwnerType == "Provider" && (q.Type == null || e.Type.ToString() == q.Type)));
        public Task<EquipmentAggregate?> Handle(GetRentalEquipmentByIdQuery q) => Task.FromResult(Items.FirstOrDefault(e => e.Id == q.EquipmentId && e.RentalInfo != null));
    }

    private class Profiles : IProfilesContextFacade
    {
        public Dictionary<int, int> Owners = new();
        public Dictionary<int, int> Providers = new();
        public Task<bool> IsUserAnOwner(int userId) => Task.FromResult(Owners.ContainsKey(userId));
        public Task<int> FetchOwnerIdByUserId(int userId) => Task.FromResult(Owners.GetValueOrDefault(userId));
        public Task<bool> IsUserAProvider(int userId) => Task.FromResult(Providers.ContainsKey(userId));
        public Task<int> FetchProviderIdByUserId(int userId) => Task.FromResult(Providers.GetValueOrDefault(userId));
        public Task<OwnerDto?> GetOwnerByIdAsync(int ownerId) => Task.FromResult<OwnerDto?>(null);
        public Task<ProviderDto?> GetProviderByIdAsync(int providerId) => Task.FromResult<ProviderDto?>(null);
        public Task<bool> OwnerExists(int ownerId) => Task.FromResult(true);
        public Task<bool> ProviderExists(int providerId) => Task.FromResult(true);
        public Task<string> FetchProviderCompanyName(int providerId) => Task.FromResult("Cold Co");
    }

    private static EquipmentAggregate Make(int id, int ownerId, string ownerType = "Owner", string type = "Freezer")
    {
        var e = new EquipmentAggregate(new CreateEquipmentCommand("Unit " + id, type, "M", "Maker", "SN" + id, "C" + id, 100m, "tech details",
            -18m, -18m, -20m, -15m, "Loc", "Addr", 0m, 0m, 1m, "kWh", 1m, ownerId, ownerType, "Owned", ""));
        typeof(EquipmentAggregate).GetProperty("Id")!.SetValue(e, id);
        return e;
    }

    private static T As<T>(T c, int id, string role) where T : ControllerBase
    {
        var http = new DefaultHttpContext();
        http.Items["User"] = new User { Id = id, Role = role };
        c.ControllerContext = new ControllerContext { HttpContext = http };
        return c;
    }

    private static readonly FakePublisher Bus = new();

    private static EquipmentsController Eq(Query q, Profiles p, int id, string role, FakeCommands? commands = null)
    {
        commands ??= new FakeCommands();
        return As(new EquipmentsController(commands, q, p,
            new OsitoPolar.EquipmentService.Application.Internal.ReadingServices.EquipmentReadingRecorder(commands, Bus, TimeProvider.System)), id, role);
    }

    private static UpdateEquipmentResource UpdateOf(EquipmentAggregate equipment, string name) => new(
        name, equipment.Type.ToString(), equipment.Model, equipment.Manufacturer, equipment.SerialNumber,
        equipment.Code, equipment.Cost, equipment.TechnicalDetails, equipment.CurrentTemperature,
        equipment.SetTemperature, equipment.OptimalTemperatureMin, equipment.OptimalTemperatureMax,
        equipment.Location.Name, equipment.Location.Address, equipment.Location.Coordinates.Latitude,
        equipment.Location.Coordinates.Longitude, equipment.EnergyConsumption.Current,
        equipment.EnergyConsumption.Unit, equipment.EnergyConsumption.Average,
        equipment.OwnershipType.ToString(), equipment.Notes);

    private static (Query, Profiles) World()
    {
        var q = new Query();
        q.Items.Add(Make(1, 10));
        q.Items.Add(Make(2, 10));
        q.Items.Add(Make(3, 11));
        return (q, new Profiles { Owners = { [100] = 10, [101] = 11 } });
    }

    [Fact]
    public async Task OwnersEndpoint_Self_ReturnsOwnEquipment_WithTotalHeader()
    {
        var (q, p) = World();
        var c = Eq(q, p, 100, "owner");
        var ok = Assert.IsType<OkObjectResult>(await c.GetEquipmentsByOwner(10, null, null));
        Assert.Equal(2, Assert.IsAssignableFrom<IEnumerable<EquipmentResource>>(ok.Value).Count());
        Assert.Equal("2", c.Response.Headers["X-Total-Count"].ToString());
    }

    [Fact]
    public async Task OwnersEndpoint_OtherOwner_Returns403()
    {
        var (q, p) = World();
        var r = await Eq(q, p, 101, "owner").GetEquipmentsByOwner(10, null, null);
        Assert.Equal(403, Assert.IsType<ObjectResult>(r).StatusCode);
    }

    [Fact]
    public async Task OwnersEndpoint_Service_MaySeeAnyOwner()
    {
        var (q, p) = World();
        Assert.IsType<OkObjectResult>(await Eq(q, p, 0, "service").GetEquipmentsByOwner(10, null, null));
    }

    [Fact]
    public async Task GetById_ServiceRole_BypassesOwnership()
    {
        var (q, p) = World();
        var r = await Eq(q, p, 0, "service").GetEquipmentById(3);
        Assert.IsType<OkObjectResult>(r.Result);
    }

    [Fact]
    public async Task GetById_OtherOwner_StillForbidden()
    {
        var (q, p) = World();
        var r = await Eq(q, p, 100, "owner").GetEquipmentById(3);
        Assert.Equal(403, Assert.IsType<ObjectResult>(r.Result).StatusCode);
    }

    [Fact]
    public async Task Provider_CanUpdateOwnEquipment()
    {
        var equipment = Make(4, 20, "Provider");
        var q = new Query { Items = { equipment } };
        var profiles = new Profiles { Providers = { [200] = 20 } };
        var commands = new FakeCommands { Target = equipment };

        var result = await Eq(q, profiles, 200, "provider", commands).UpdateEquipment(4, UpdateOf(equipment, "Updated unit"));

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal("Updated unit", equipment.Name);
        Assert.Single(commands.Updated);
    }

    [Fact]
    public async Task Provider_CanUpdateOwnEquipmentOperations()
    {
        var equipment = Make(4, 20, "Provider");
        var q = new Query { Items = { equipment } };
        var profiles = new Profiles { Providers = { [200] = 20 } };
        var commands = new FakeCommands { Target = equipment };

        var result = await Eq(q, profiles, 200, "provider", commands).UpdateEquipmentOperations(
            4, new EquipmentOperationParametersResource { Temperature = -17m });

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(-17m, equipment.SetTemperature);
        Assert.Single(commands.TemperatureUpdates);
    }

    [Fact]
    public async Task Provider_CanDeleteOwnEquipment()
    {
        var equipment = Make(4, 20, "Provider");
        var q = new Query { Items = { equipment } };
        var profiles = new Profiles { Providers = { [200] = 20 } };
        var commands = new FakeCommands();

        var result = await Eq(q, profiles, 200, "provider", commands).DeleteEquipment(4);

        Assert.IsType<NoContentResult>(result);
        Assert.Single(commands.Deleted);
    }

    [Fact]
    public async Task MatchingNumericProfileId_WithDifferentType_IsForbidden()
    {
        var equipment = Make(4, 20, "Owner");
        var q = new Query { Items = { equipment } };
        var profiles = new Profiles { Providers = { [200] = 20 } };

        var result = await Eq(q, profiles, 200, "provider").DeleteEquipment(4);

        Assert.Equal(403, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task List_PagesWithTotalHeader()
    {
        var (q, p) = World();
        var c = Eq(q, p, 100, "owner");
        var ok = Assert.IsType<OkObjectResult>(await c.GetAllEquipments(2, 1));
        Assert.Single(Assert.IsAssignableFrom<IEnumerable<EquipmentResource>>(ok.Value));
        Assert.Equal("2", c.Response.Headers["X-Total-Count"].ToString());
    }

    [Fact]
    public async Task PostReading_Returns202_NotAFakeId()
    {
        var (q, p) = World();
        var r = await Eq(q, p, 100, "owner").CreateEquipmentReading(1, new CreateEquipmentReadingResource { Type = "temperature", Value = -17m, Unit = "celsius" });
        var accepted = Assert.IsType<AcceptedResult>(r);
        var json = JsonSerializer.Serialize(accepted.Value);
        Assert.Contains("\"accepted\":true", json);
        Assert.DoesNotContain("persisted", json);
        Assert.DoesNotContain("\"id\"", json.ToLower());
        Assert.Contains(Bus.Sent, e => e.EquipmentId == 1);
    }

    // ---- rental adapters ----

    private static RentalEquipmentController Rental(Query q, Profiles p, int id, string role) =>
        As(new RentalEquipmentController(q, p, new ConfigurationBuilder().Build()), id, role);

    private static Query RentalWorld()
    {
        var q = new Query();
        var published = Make(5, 900, "Provider", "ColdRoom");
        published.PublishForRent(250m, 900);
        q.Items.Add(published);
        var rented = Make(6, 900, "Provider", "Freezer");
        rented.PublishForRent(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60), 120m, 900);
        rented.AssignRental(10);
        q.Items.Add(rented);
        return q;
    }

    [Fact]
    public async Task Catalog_ExposesFrontendFields_AndFiltersAvailableAndSearch()
    {
        var q = RentalWorld();
        var c = Rental(q, new Profiles(), 1, "owner");
        var ok = Assert.IsType<OkObjectResult>(await c.GetAvailableRentalEquipment(null, null, true, "unit 5", null, null));
        var json = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("\"monthlyPrice\":250", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("minimumRentalPeriod", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("technicalSpecs", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Unit 5", json);
        Assert.DoesNotContain("Unit 6", json);
    }

    [Fact]
    public async Task Catalog_TypeFilter_AcceptsSnakeCaseAndOutputsIt()
    {
        var q = RentalWorld();
        var ok = Assert.IsType<OkObjectResult>(await Rental(q, new Profiles(), 1, "owner").GetAvailableRentalEquipment("cold_room", null, null, null, null, null));
        Assert.Contains("cold_room", JsonSerializer.Serialize(ok.Value));
    }

    [Fact]
    public async Task Pricing_ReturnsServerSideTiers()
    {
        var q = RentalWorld();
        var ok = Assert.IsType<OkObjectResult>(await Rental(q, new Profiles(), 1, "owner").GetRentalPricing(5));
        var json = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("baseMonthlyPrice", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("250", json);
        Assert.Contains("discounts", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Pricing_Unknown_Is404()
    {
        var r = await Rental(RentalWorld(), new Profiles(), 1, "owner").GetRentalPricing(99);
        Assert.Equal(404, Assert.IsType<ObjectResult>(r).StatusCode);
    }

    [Fact]
    public async Task MyRequests_ListsEquipmentTheCallerRented()
    {
        var q = RentalWorld();
        var p = new Profiles { Owners = { [100] = 10 } };
        var ok = Assert.IsType<OkObjectResult>(await Rental(q, p, 100, "owner").GetMyRentalRequests());
        var json = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("Unit 6", json);
        Assert.DoesNotContain("Unit 5", json);
    }

    [Theory]
    [InlineData(typeof(EquipmentsController), "GetEquipmentsByOwner", "owners/{ownerId:int}")]
    [InlineData(typeof(RentalEquipmentController), "GetRentalPricing", "{equipmentId:int}/pricing")]
    [InlineData(typeof(RentalEquipmentController), "GetMyRentalRequests", "requests/mine")]
    public void Routes_Exist(Type controller, string action, string template) =>
        Assert.Contains(template, controller.GetMethod(action)!.GetCustomAttributes<HttpMethodAttribute>().Select(a => a.Template));
}
