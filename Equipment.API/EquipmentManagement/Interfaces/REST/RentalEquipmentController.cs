using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swashbuckle.AspNetCore.Annotations;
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
        [FromQuery] decimal? maxPrice = null)
    {
        try
        {
            Console.WriteLine($"[RentalEquipment] Getting rental equipment - type: {type}, maxPrice: {maxPrice}");

            // Query available rental equipment
            var query = new GetAvailableRentalEquipmentQuery(type, maxPrice);
            var equipments = await _equipmentQueryService.Handle(query);

            // Transform to API response
            var response = equipments.Select(e => new
            {
                id = e.Id,
                name = e.Name,
                type = e.Type.ToString(),
                model = e.Model,
                manufacturer = e.Manufacturer,
                serialNumber = e.SerialNumber,
                monthlyFee = e.RentalInfo?.MonthlyFee ?? 0,
                availableFrom = e.RentalInfo?.StartDate,
                availableUntil = e.RentalInfo?.EndDate,
                providerId = e.RentalInfo?.ProviderId ?? 0,
                location = new
                {
                    name = e.Location.Name,
                    address = e.Location.Address,
                    latitude = e.Location.Coordinates.Latitude,
                    longitude = e.Location.Coordinates.Longitude
                },
                technicalDetails = e.TechnicalDetails,
                notes = e.Notes,
                description = e.TechnicalDetails, // Frontend might expect 'description'
                // Equipment is available if it has NO rental dates (hasn't been rented yet)
                isAvailable = e.RentalInfo?.StartDate == null && e.RentalInfo?.EndDate == null,
                currentTemperature = e.CurrentTemperature
            });

            var responseList = response.ToList();
            Console.WriteLine($"[RentalEquipment] Returning {responseList.Count} equipment items");
            if (responseList.Any())
            {
                Console.WriteLine($"[RentalEquipment] First equipment ID: {responseList.First().id}");
                Console.WriteLine($"[RentalEquipment] All IDs: {string.Join(", ", responseList.Select(e => e.id))}");
            }
            return Ok(responseList);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RentalEquipment] Error: {ex.Message}");
            return BadRequest(new { message = ex.Message });
        }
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
