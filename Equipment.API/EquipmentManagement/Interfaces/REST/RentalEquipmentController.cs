using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swashbuckle.AspNetCore.Annotations;
using OsitoPolar.EquipmentService.Shared.Contracts;
using OsitoPolar.EquipmentService.Domain.Model.Queries;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.EquipmentService.Shared.Domain.Model;
using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;
using Stripe.Checkout;
using Stripe;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Payments;

namespace OsitoPolar.EquipmentService.Interfaces.REST;

/// <summary>
/// RESTful API Controller for Rental Equipment Marketplace
/// Allows Owners to browse equipment published by Providers for rent
/// </summary>
/// <remarks>
/// PHASE 2: Using [AllowAnonymous] for inter-service communication
/// Authentication will be handled by API Gateway in Phase 3
/// </remarks>
[ApiController]
[Route("api/v1/rental-equipment")]
[Produces(MediaTypeNames.Application.Json)]
[SwaggerTag("Rental Equipment Marketplace")]
public class RentalEquipmentController : ControllerBase
{
    private readonly IEquipmentQueryService _equipmentQueryService;
    private readonly IProfilesContextFacade _profilesFacade;
    private readonly IConfiguration _configuration;

    public RentalEquipmentController(
        IEquipmentQueryService equipmentQueryService,
        IProfilesContextFacade profilesFacade,
        IConfiguration configuration)
    {
        _equipmentQueryService = equipmentQueryService;
        _profilesFacade = profilesFacade;
        _configuration = configuration;

        // Initialize Stripe API key
        StripeConfiguration.ApiKey = _configuration["PaymentProviders:Stripe:SecretKey"];
    }

    /// <summary>
    /// Get all equipment available for rent in the marketplace
    /// </summary>
    [AllowAnonymous]
    [HttpGet]
    [SwaggerOperation(
        Summary = "Get Available Rental Equipment",
        Description = "Returns all equipment currently available for rent in the marketplace. Providers publish equipment here for Owners to rent.",
        OperationId = "GetAvailableRentalEquipment")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment list retrieved successfully")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Invalid request parameters")]
    public async Task<IActionResult> GetAvailableRentalEquipment(
        [FromQuery] string? type = null,
        [FromQuery] decimal? maxPrice = null,
        [FromQuery] bool? isAvailable = null,
        [FromQuery] string? q = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        // the frontend sends snake_case types (cold_room); the query compares enum names
        if (!string.IsNullOrWhiteSpace(type))
            type = Enum.GetNames<Domain.Model.ValueObjects.EEquipmentType>().FirstOrDefault(n => SnakeCase.Key(n) == SnakeCase.Key(type)) ?? type;
        var equipments = await _equipmentQueryService.Handle(new GetAvailableRentalEquipmentQuery(type, maxPrice));
        var items = equipments.Select(ToCatalogItem).ToList();
        if (isAvailable == true) items = items.Where(i => i.isAvailable).ToList();
        if (!string.IsNullOrWhiteSpace(q))
            items = items.Where(i => $"{i.name} {i.model}".Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        return this.PagedOk(items, page, pageSize);
    }

    /// <summary>Catalog row in the frontend vocabulary (monthlyPrice, technicalSpecs, stock...) plus the original fields.</summary>
    internal static CatalogItem ToCatalogItem(Domain.Model.Aggregates.Equipment e)
    {
        var monthly = e.RentalInfo?.MonthlyFee ?? 0;
        return new CatalogItem(
            id: e.Id, name: e.Name, type: SnakeCase.Of(e.Type.ToString()), model: e.Model, manufacturer: e.Manufacturer,
            serialNumber: e.SerialNumber, monthlyFee: monthly, monthlyPrice: monthly, currency: "$",
            availableFrom: e.RentalInfo?.StartDate, availableUntil: e.RentalInfo?.EndDate, providerId: e.RentalInfo?.ProviderId ?? 0,
            location: new { name = e.Location.Name, address = e.Location.Address, latitude = e.Location.Coordinates.Latitude, longitude = e.Location.Coordinates.Longitude },
            technicalDetails: e.TechnicalDetails, technicalSpecs: e.TechnicalDetails, description: e.TechnicalDetails, notes: e.Notes,
            // available = nobody holds it yet (no rental dates). One physical unit per row.
            isAvailable: e.RentalInfo?.StartDate == null && e.RentalInfo?.EndDate == null, stock: 1, minimumRentalPeriod: 1,
            features: Array.Empty<string>(), imageUrl: (string?)null, currentTemperature: e.CurrentTemperature);
    }

    /// <summary>Server-side pricing tiers for one catalog item (frontend: /rentalPricing?rentalEquipmentId=).</summary>
    [AllowAnonymous]
    [HttpGet("{equipmentId:int}/pricing")]
    [SwaggerOperation(Summary = "Get rental pricing tiers", OperationId = "GetRentalPricing")]
    public async Task<IActionResult> GetRentalPricing(int equipmentId)
    {
        var equipment = await _equipmentQueryService.Handle(new GetRentalEquipmentByIdQuery(equipmentId));
        if (equipment?.RentalInfo == null)
            return new ObjectResult(new ProblemDetails { Status = 404, Title = "Not found", Detail = "Rental equipment not found." }) { StatusCode = 404 };
        return Ok(PricingFor(equipment));
    }

    /// <summary>Same data as an array, matching the json-server shape the frontend calls today.</summary>
    [AllowAnonymous]
    [HttpGet("pricing")]
    [SwaggerOperation(Summary = "Get rental pricing by query", OperationId = "GetRentalPricingByQuery")]
    public async Task<IActionResult> GetRentalPricingByQuery([FromQuery] int rentalEquipmentId)
    {
        var equipment = await _equipmentQueryService.Handle(new GetRentalEquipmentByIdQuery(rentalEquipmentId));
        return Ok(equipment?.RentalInfo == null ? Array.Empty<object>() : new[] { PricingFor(equipment) });
    }

    // Volume discounts are a product rule kept here, not in the client: the checkout recomputes the amount server-side.
    private static object PricingFor(Domain.Model.Aggregates.Equipment e) => new
    {
        id = e.Id,
        rentalEquipmentId = e.Id,
        baseMonthlyPrice = e.RentalInfo!.MonthlyFee,
        currency = "$",
        discounts = new[] { new { months = 3, percentage = 5 }, new { months = 6, percentage = 10 }, new { months = 12, percentage = 15 } },
        setupFee = 0,
        deliveryFee = 0,
        insuranceMonthlyFee = 0
    };

    /// <summary>Equipment the caller (an owner) took on rent: the closest thing to "my rental requests".</summary>
    [HttpGet("requests/mine")]
    [SwaggerOperation(Summary = "My rented equipment", OperationId = "GetMyRentalRequests")]
    public async Task<IActionResult> GetMyRentalRequests()
    {
        var user = (User?)HttpContext.Items["User"];
        if (user == null) return Unauthorized(new ProblemDetails { Status = 401, Title = "Unauthorized" });
        var ownerId = await _profilesFacade.FetchOwnerIdByUserId(user.Id);
        if (ownerId == 0)
            return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails { Status = 403, Title = "Forbidden", Detail = "Only owners have rental requests." });

        var mine = (await _equipmentQueryService.Handle(new GetEquipmentsByOwnerIdQuery(ownerId)))
            .Where(e => e.RentalInfo != null && e.OwnerType == "Owner")
            .Select(e => new
            {
                id = e.Id,
                rentalEquipmentId = e.Id,
                userId = user.Id,
                status = "active",
                equipmentName = e.Name,
                totalMonthlyPrice = e.RentalInfo!.MonthlyFee,
                startDate = e.RentalInfo.StartDate,
                endDate = e.RentalInfo.EndDate,
                providerId = e.RentalInfo.ProviderId
            }).ToList();
        return Ok(mine);
    }

    /// <summary>
    /// Get rental equipment by ID
    /// </summary>
    [AllowAnonymous]
    [HttpGet("{equipmentId:int}")]
    [SwaggerOperation(
        Summary = "Get Rental Equipment by ID",
        Description = "Returns detailed information about specific rental equipment",
        OperationId = "GetRentalEquipmentById")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment found")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    public async Task<IActionResult> GetRentalEquipmentById(int equipmentId)
    {
        try
        {
            Console.WriteLine($"[RentalEquipment] Getting equipment by ID: {equipmentId}");

            var query = new GetRentalEquipmentByIdQuery(equipmentId);
            var equipment = await _equipmentQueryService.Handle(query);

            if (equipment == null)
                return NotFound(new { message = $"Equipment with ID {equipmentId} not found or not available for rent" });

            // Get provider details using Facade
            var providerCompanyName = await _profilesFacade.FetchProviderCompanyName(equipment.RentalInfo!.ProviderId);

            var response = new
            {
                id = equipment.Id,
                name = equipment.Name,
                type = equipment.Type.ToString(),
                model = equipment.Model,
                manufacturer = equipment.Manufacturer,
                serialNumber = equipment.SerialNumber,
                monthlyFee = equipment.RentalInfo.MonthlyFee,
                availableFrom = equipment.RentalInfo.StartDate,
                availableUntil = equipment.RentalInfo.EndDate,
                providerId = equipment.RentalInfo.ProviderId,
                providerName = !string.IsNullOrEmpty(providerCompanyName) ? providerCompanyName : "Unknown Provider",
                location = new
                {
                    name = equipment.Location.Name,
                    address = equipment.Location.Address,
                    latitude = equipment.Location.Coordinates.Latitude,
                    longitude = equipment.Location.Coordinates.Longitude
                },
                technicalDetails = equipment.TechnicalDetails,
                notes = equipment.Notes,
                description = equipment.TechnicalDetails,
                // Equipment is available if it hasn't been rented yet (NULL dates)
                isAvailable = equipment.RentalInfo.StartDate == null && equipment.RentalInfo.EndDate == null,
                currentTemperature = equipment.CurrentTemperature,
                setTemperature = equipment.SetTemperature,
                optimalTemperatureMin = equipment.OptimalTemperatureMin,
                optimalTemperatureMax = equipment.OptimalTemperatureMax,
                cost = equipment.Cost
            };

            return Ok(response);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RentalEquipment] Error: {ex.Message}");
            return NotFound(new { message = $"Equipment with ID {equipmentId} not found" });
        }
    }

    /// <summary>
    /// Create rental request and Stripe checkout session (Owners only)
    /// </summary>
    [HttpPost("request")]
    [SwaggerOperation(
        Summary = "Request Equipment Rental",
        Description = "Owner creates rental request and receives Stripe checkout URL to pay.",
        OperationId = "CreateRentalRequest")]
    [SwaggerResponse(StatusCodes.Status200OK, "Checkout session created")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Equipment not available or invalid request")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Only owners can rent equipment")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    public async Task<IActionResult> CreateRentalRequest([FromBody] CreateRentalRequestResource resource)
    {
        try
        {
            // Verify user is an Owner
            var user = (User?)HttpContext.Items["User"];
            if (user == null)
                return Unauthorized(new { message = "User not authenticated" });

            var ownerId = await _profilesFacade.FetchOwnerIdByUserId(user.Id);
            if (ownerId == 0)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "Only owners can rent equipment" });

            Console.WriteLine($"[RentalRequest] Owner {ownerId} requesting rental for equipment {resource.EquipmentId}, months: {resource.Months}");

            // Verify equipment is available for rent
            var query = new GetRentalEquipmentByIdQuery(resource.EquipmentId);
            var equipment = await _equipmentQueryService.Handle(query);

            if (equipment == null || equipment.RentalInfo == null)
                return NotFound(new { message = "Equipment not found or not available for rent" });

            // Check if equipment is already rented
            if (equipment.OwnerType == "Owner")
                return BadRequest(new { message = "Equipment is already rented" });

            // Calculate total cost
            var totalAmount = equipment.RentalInfo.MonthlyFee * resource.Months;
            Console.WriteLine($"[RentalRequest] Total amount: {totalAmount} ({resource.Months} months × ${equipment.RentalInfo.MonthlyFee})");

            // Create Stripe Checkout Session
            // Redirect URLs must belong to Payments:AllowedRedirectOrigins (default: local dev origin only)
            var origins = _configuration.GetSection("Payments:AllowedRedirectOrigins").Get<string[]>()
                          ?? new[] { _configuration["Payments:AllowedRedirectOrigins"] ?? "http://localhost:5173" };
            var redirects = new RedirectUrlPolicy(origins);
            var successUrl = resource.SuccessUrl ?? (redirects.DefaultOrigin != null ? $"{redirects.DefaultOrigin}/rental/success" : null);
            var cancelUrl = resource.CancelUrl ?? (redirects.DefaultOrigin != null ? $"{redirects.DefaultOrigin}/rental/cancel" : null);
            if (!redirects.IsAllowed(successUrl) || !redirects.IsAllowed(cancelUrl))
                return BadRequest(new { message = "Redirect URL is not allowed" });

            var options = new SessionCreateOptions
            {
                PaymentMethodTypes = new List<string> { "card" },
                LineItems = new List<SessionLineItemOptions>
                {
                    new SessionLineItemOptions
                    {
                        PriceData = new SessionLineItemPriceDataOptions
                        {
                            Currency = "usd",
                            ProductData = new SessionLineItemPriceDataProductDataOptions
                            {
                                Name = $"Rental: {equipment.Name}",
                                Description = $"{resource.Months} month(s) rental - {equipment.Type} {equipment.Model}"
                            },
                            UnitAmount = (long)(totalAmount * 100), // Convert to cents
                        },
                        Quantity = 1,
                    },
                },
                Mode = "payment",
                SuccessUrl = $"{successUrl}?session_id={{CHECKOUT_SESSION_ID}}",
                CancelUrl = cancelUrl,
                Metadata = new Dictionary<string, string>
                {
                    { "equipmentId", resource.EquipmentId.ToString() },
                    { "ownerId", ownerId.ToString() },
                    { "providerId", equipment.RentalInfo.ProviderId.ToString() },
                    { "months", resource.Months.ToString() },
                    { "monthlyFee", equipment.RentalInfo.MonthlyFee.ToString() }
                }
            };

            var service = new SessionService();
            var session = await service.CreateAsync(options, new RequestOptions
            {
                IdempotencyKey = RentalCheckoutKey.For(resource.EquipmentId, ownerId, resource.Months)
            });

            Console.WriteLine($"[RentalRequest] Stripe checkout session created: {session.Id}");

            return Ok(new
            {
                checkoutUrl = session.Url,
                sessionId = session.Id,
                totalAmount,
                months = resource.Months,
                monthlyFee = equipment.RentalInfo.MonthlyFee,
                equipment = new
                {
                    id = equipment.Id,
                    name = equipment.Name,
                    type = equipment.Type.ToString()
                }
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RentalRequest] Error: {ex.Message}");
            return BadRequest(new { message = "Failed to create rental checkout" });
        }
    }
}

/// <summary>
/// Resource for creating rental request
/// </summary>
public record CreateRentalRequestResource
{
    public int EquipmentId { get; init; }
    public int Months { get; init; }
    public string? SuccessUrl { get; init; }
    public string? CancelUrl { get; init; }
}

/// <summary>Catalog row; named fields keep the JSON property names explicit.</summary>
internal record CatalogItem(int id, string name, string type, string model, string manufacturer, string serialNumber,
    decimal monthlyFee, decimal monthlyPrice, string currency, DateTimeOffset? availableFrom, DateTimeOffset? availableUntil,
    int providerId, object location, string technicalDetails, string technicalSpecs, string description, string notes,
    bool isAvailable, int stock, int minimumRentalPeriod, string[] features, string? imageUrl, decimal currentTemperature);
