using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swashbuckle.AspNetCore.Annotations;
using OsitoPolar.EquipmentService.Application.Internal.ReadingServices;
using OsitoPolar.EquipmentService.Shared.Contracts;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Pipeline.Middleware;
using OsitoPolar.EquipmentService.Domain.Model.Commands;
using OsitoPolar.EquipmentService.Domain.Model.Queries;
using OsitoPolar.EquipmentService.Domain.Services;
using OsitoPolar.EquipmentService.Interfaces.REST.Resources;
using OsitoPolar.EquipmentService.Interfaces.REST.Transform;
using OsitoPolar.EquipmentService.Shared.Domain.Model;
using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;

namespace OsitoPolar.EquipmentService.Interfaces.REST;

/// <summary>
/// RESTful API Controller for Equipment Management
/// </summary>
/// <remarks>
/// Protected by RequestAuthorizationMiddleware (bearer token required)
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]  // Will become /api/v1/equipments due to KebabCaseRouteNamingConvention
[Produces(MediaTypeNames.Application.Json)]
[SwaggerTag("Available Equipment Endpoints")]
public class EquipmentsController : ControllerBase
{
    private readonly IEquipmentCommandService _equipmentCommandService;
    private readonly IEquipmentQueryService _equipmentQueryService;
    private readonly IProfilesContextFacade _profilesFacade;
    private readonly EquipmentReadingRecorder _readingRecorder;

    public EquipmentsController(
        IEquipmentCommandService equipmentCommandService,
        IEquipmentQueryService equipmentQueryService,
        IProfilesContextFacade profilesFacade,
        EquipmentReadingRecorder readingRecorder)
    {
        _readingRecorder = readingRecorder;
        _equipmentCommandService = equipmentCommandService;
        _equipmentQueryService = equipmentQueryService;
        _profilesFacade = profilesFacade;
    }

    /// <summary>
    /// Helper method to get the authenticated owner ID
    /// </summary>
    /// <returns>The owner ID or error result</returns>
    private async Task<(ActionResult? error, int? ownerId)> GetAuthenticatedOwnerId()
    {
        var user = (User?)HttpContext.Items["User"];
        if (user == null)
            return (Unauthorized(new { message = "User not authenticated" }), null);

        var isOwner = await _profilesFacade.IsUserAnOwner(user.Id);
        if (!isOwner)
            return (StatusCode(StatusCodes.Status403Forbidden,
                new { message = "User is not an owner. Only owners can manage equipment." }), null);

        var ownerId = await _profilesFacade.FetchOwnerIdByUserId(user.Id);
        if (ownerId == 0)
            return (StatusCode(StatusCodes.Status403Forbidden,
                new { message = "Owner profile not found." }), null);

        return (null, ownerId);
    }

    /// <summary>
    /// Helper method to get the authenticated user profile (Owner or Provider)
    /// Both user types can manage equipment
    /// </summary>
    /// <returns>The profile ID and user type or error result</returns>
    private async Task<(ActionResult? error, int? profileId, string? userType)> GetAuthenticatedUserProfile()
    {
        var user = (User?)HttpContext.Items["User"];
        if (user == null)
            return (Unauthorized(new { message = "User not authenticated" }), null, null);

        // Check if user is an Owner
        var isOwner = await _profilesFacade.IsUserAnOwner(user.Id);
        if (isOwner)
        {
            var ownerId = await _profilesFacade.FetchOwnerIdByUserId(user.Id);
            if (ownerId != 0)
                return (null, ownerId, "Owner");
        }

        // Check if user is a Provider
        var isProvider = await _profilesFacade.IsUserAProvider(user.Id);
        if (isProvider)
        {
            var providerId = await _profilesFacade.FetchProviderIdByUserId(user.Id);
            if (providerId != 0)
                return (null, providerId, "Provider");
        }

        return (StatusCode(StatusCodes.Status403Forbidden,
            new { message = "User must be an owner or provider to manage equipment." }), null, null);
    }

    private static bool BelongsToProfile(int ownerId, string ownerType, int profileId, string userType) =>
        ownerId == profileId && string.Equals(ownerType, userType, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets all equipments for the authenticated user (Owner or Provider).
    /// </summary>
    /// <returns>A list of equipments owned by the authenticated user.</returns>
    [HttpGet]
    [SwaggerOperation(
        Summary = "Get All Equipments",
        Description = "Gets all equipments for the authenticated user (Owner or Provider)",
        OperationId = "GetAllEquipments")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipments retrieved successfully")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "User not authenticated")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "User is not an owner or provider")]
    public async Task<IActionResult> GetAllEquipments([FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        // Get authenticated user profile (Owner or Provider)
        var (error, profileId, userType) = await GetAuthenticatedUserProfile();
        if (error != null) return error;

        var equipments = await _equipmentQueryService.Handle(new GetEquipmentsByOwnerIdQuery(profileId!.Value));
        var resources = equipments.Select(EquipmentResourceFromEntityAssembler.ToResourceFromEntity).ToList();
        return this.PagedOk(resources, page, pageSize);
    }

    /// <summary>
    /// Equipment of one owner/provider profile. Self (same profile id) or admin/service only.
    /// </summary>
    [HttpGet("owners/{ownerId:int}")]
    [SwaggerOperation(
        Summary = "Get Equipments by Owner",
        Description = "Returns the equipment of a profile; callers may only ask for their own profile unless admin/service.",
        OperationId = "GetEquipmentsByOwner")]
    public async Task<IActionResult> GetEquipmentsByOwner(int ownerId, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var caller = HttpContext.GetCaller();
        if (caller == null) return Unauthorized(new ProblemDetails { Status = 401, Title = "Unauthorized" });
        if (!caller.IsPrivileged())
        {
            var (error, profileId, _) = await GetAuthenticatedUserProfile();
            if (error != null) return error;
            if (profileId != ownerId)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new ProblemDetails { Status = 403, Title = "Forbidden", Detail = "You can only list your own equipment." });
        }

        var equipments = await _equipmentQueryService.Handle(new GetEquipmentsByOwnerIdQuery(ownerId));
        var resources = equipments.Select(EquipmentResourceFromEntityAssembler.ToResourceFromEntity).ToList();
        return this.PagedOk(resources, page, pageSize);
    }

    /// <summary>
    /// Gets equipment by its unique identifier.
    /// </summary>
    /// <param name="equipmentId">Equipment identifier</param>
    /// <returns>Equipment details</returns>
    [HttpGet("{equipmentId:int}")]
    [SwaggerOperation(
        Summary = "Get Equipment by Id",
        Description = "Returns equipment by its unique identifier if it belongs to the authenticated user (Owner or Provider).",
        OperationId = "GetEquipmentById")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment found", typeof(EquipmentResource))]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Equipment does not belong to the authenticated user")]
    public async Task<ActionResult<EquipmentResource>> GetEquipmentById(int equipmentId)
    {
        // Internal callers (service tokens) and admins may read any equipment; everyone else needs a profile
        var privileged = HttpContext.GetCaller()?.IsPrivileged() == true;
        int? profileId = null;
        if (!privileged)
        {
            var (error, id, userType) = await GetAuthenticatedUserProfile();
            if (error != null) return error;
            profileId = id;
        }

        var getEquipmentByIdQuery = new GetEquipmentByIdQuery(equipmentId);
        var equipment = await _equipmentQueryService.Handle(getEquipmentByIdQuery);

        if (equipment == null)
            return NotFound($"Equipment with ID {equipmentId} not found");

        // Check if equipment belongs to the authenticated user
        if (!privileged && equipment.OwnerId != profileId!.Value)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "You don't have permission to view this equipment" });

        var equipmentResource = EquipmentResourceFromEntityAssembler.ToResourceFromEntity(equipment);
        return Ok(equipmentResource);
    }


    /// <summary>
    /// Creates new equipment in the system.
    /// Equipment will be automatically associated with the authenticated user (Owner or Provider).
    /// </summary>
    /// <param name="resource">Equipment creation data</param>
    /// <returns>Created equipment</returns>
    [HttpPost]
    [SwaggerOperation(
        Summary = "Create Equipment",
        Description = "Creates a new equipment in the system. Equipment is automatically associated with the authenticated user (Owner or Provider).",
        OperationId = "CreateEquipment")]
    [SwaggerResponse(StatusCodes.Status201Created, "Equipment created", typeof(EquipmentResource))]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "The equipment could not be created")]
    [SwaggerResponse(StatusCodes.Status401Unauthorized, "User not authenticated")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "User is not an owner or provider")]
    [SwaggerResponse(StatusCodes.Status409Conflict, "Equipment with serial number or code already exists")]
    public async Task<ActionResult<EquipmentResource>> CreateEquipment([FromBody] CreateEquipmentResource resource)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        // Get authenticated user profile (Owner or Provider)
        var (error, profileId, userType) = await GetAuthenticatedUserProfile();
        if (error != null) return error;

        try
        {
            // Create command with authenticated user's ID
            var createEquipmentCommand = CreateEquipmentCommandFromResourceAssembler.ToCommandFromResource(
                resource,
                profileId!.Value,
                userType!);
            var equipment = await _equipmentCommandService.Handle(createEquipmentCommand);

            if (equipment == null)
                return BadRequest("Equipment could not be created");

            var equipmentResource = EquipmentResourceFromEntityAssembler.ToResourceFromEntity(equipment);
            return CreatedAtAction(nameof(GetEquipmentById), new { equipmentId = equipment.Id }, equipmentResource);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Update equipment operation parameters (temperature, power state, location, etc.)
    /// This is the unified endpoint for all equipment parameter updates as requested by professor:
    /// "UN SOLO EQUIPMENT OID OPERATION PARAMETERES PARA ACTUALIZAR"
    /// </summary>
    /// <param name="equipmentId">Equipment identifier</param>
    /// <param name="resource">Equipment operation parameters to update</param>
    /// <returns>Updated equipment</returns>
    [HttpPatch("{equipmentId:int}/operations")]
    [SwaggerOperation(
        Summary = "Update Equipment Operation Parameters",
        Description = "Updates equipment operation parameters (temperature, power state, location) in a single unified endpoint. This replaces the separate /temperature, /power, and /location endpoints.",
        OperationId = "UpdateEquipmentOperations")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment operations updated", typeof(EquipmentResource))]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Equipment does not belong to the authenticated owner or provider")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Invalid operation parameters")]
    public async Task<ActionResult<EquipmentResource>> UpdateEquipmentOperations(
        int equipmentId,
        [FromBody] EquipmentOperationParametersResource resource)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var (error, profileId, userType) = await GetAuthenticatedUserProfile();
        if (error != null) return error;

        var equipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
        if (equipment == null)
            return NotFound($"Equipment with ID {equipmentId} not found");

        // Check ownership
        if (!BelongsToProfile(equipment.OwnerId, equipment.OwnerType, profileId!.Value, userType!))
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "You don't have permission to modify this equipment" });

        try
        {
            // Handle temperature update
            if (resource.Temperature.HasValue)
            {
                var updateTemperatureCommand = new UpdateEquipmentTemperatureCommand(equipmentId, resource.Temperature.Value);
                await _equipmentCommandService.Handle(updateTemperatureCommand);
            }

            // Handle power state update
            if (!string.IsNullOrEmpty(resource.PowerState))
            {
                bool isPoweredOn = resource.PowerState.ToUpper() == "ON";
                var updatePowerStateCommand = new UpdateEquipmentPowerStateCommand(equipmentId, isPoweredOn);
                await _equipmentCommandService.Handle(updatePowerStateCommand);
            }

            // Handle location update
            if (resource.Location != null)
            {
                var updateLocationCommand = new UpdateEquipmentLocationCommand(
                    equipmentId,
                    resource.Location.Address, // Using Address as LocationName for compatibility
                    resource.Location.Address,
                    (decimal)resource.Location.Latitude,
                    (decimal)resource.Location.Longitude
                );
                await _equipmentCommandService.Handle(updateLocationCommand);
            }

            // Get updated equipment
            var updatedEquipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
            var equipmentResource = EquipmentResourceFromEntityAssembler.ToResourceFromEntity(updatedEquipment!);
            
            return Ok(equipmentResource);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Complete equipment update (replaces entire equipment resource)
    /// </summary>
    /// <param name="equipmentId">Equipment identifier</param>
    /// <param name="resource">Complete equipment data</param>
    /// <returns>Updated equipment</returns>
    [HttpPut("{equipmentId:int}")]
    [SwaggerOperation(
        Summary = "Update Complete Equipment",
        Description = "Updates the complete equipment resource (full replacement).",
        OperationId = "UpdateEquipment")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment updated", typeof(EquipmentResource))]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Equipment does not belong to the authenticated owner or provider")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Invalid equipment data")]
    public async Task<ActionResult<EquipmentResource>> UpdateEquipment(
        int equipmentId, 
        [FromBody] UpdateEquipmentResource resource)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var (error, profileId, userType) = await GetAuthenticatedUserProfile();
        if (error != null) return error;

        var equipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
        if (equipment == null)
            return NotFound($"Equipment with ID {equipmentId} not found");

        if (!BelongsToProfile(equipment.OwnerId, equipment.OwnerType, profileId!.Value, userType!))
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "You don't have permission to modify this equipment" });

        try
        {
            var command = UpdateEquipmentCommandFromResourceAssembler.ToCommandFromResource(equipmentId, resource);
            var updatedEquipment = await _equipmentCommandService.Handle(command);
            if (updatedEquipment == null)
                return NotFound($"Equipment with ID {equipmentId} not found");

            return Ok(EquipmentResourceFromEntityAssembler.ToResourceFromEntity(updatedEquipment));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Delete equipment
    /// </summary>
    /// <param name="equipmentId">Equipment identifier</param>
    /// <returns>No content if successful</returns>
    [HttpDelete("{equipmentId:int}")]
    [SwaggerOperation(
        Summary = "Delete Equipment",
        Description = "Deletes an equipment from the system.",
        OperationId = "DeleteEquipment")]
    [SwaggerResponse(StatusCodes.Status204NoContent, "Equipment deleted successfully")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Equipment does not belong to the authenticated owner or provider")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Equipment cannot be deleted due to business rules")]
    public async Task<ActionResult> DeleteEquipment(int equipmentId)
    {
        var (error, profileId, userType) = await GetAuthenticatedUserProfile();
        if (error != null) return error;

        // Check if equipment exists and belongs to owner
        var equipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
        if (equipment == null)
            return NotFound($"Equipment with ID {equipmentId} not found");

        // Check ownership
        if (!BelongsToProfile(equipment.OwnerId, equipment.OwnerType, profileId!.Value, userType!))
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "You don't have permission to delete this equipment" });

        try
        {
            var deleteEquipmentCommand = new DeleteEquipmentCommand(equipmentId);
            var wasDeleted = await _equipmentCommandService.Handle(deleteEquipmentCommand);

            if (!wasDeleted)
                return NotFound($"Equipment with ID {equipmentId} not found");

            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
    /// <summary>
    /// Create equipment reading (temperature, energy)
    /// POST operations moved from Analytics to Equipment Management as per professor's feedback
    /// </summary>
    /// <param name="equipmentId">Equipment identifier</param>
    /// <param name="resource">Reading data</param>
    /// <returns>Created reading confirmation</returns>
    [HttpPost("{equipmentId:int}/readings")]
    [SwaggerOperation(
        Summary = "Create Equipment Reading",
        Description = "Records a new reading (temperature, energy) for equipment. Moved from Analytics to Equipment Management per professor's requirements.",
        OperationId = "CreateEquipmentReading")]
    [SwaggerResponse(StatusCodes.Status202Accepted, "Reading accepted and forwarded to Analytics")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Equipment does not belong to the authenticated owner")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Invalid reading data")]
    public async Task<ActionResult> CreateEquipmentReading(
        int equipmentId,
        [FromBody] CreateEquipmentReadingResource resource)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        // Get authenticated owner
        var (error, ownerId) = await GetAuthenticatedOwnerId();
        if (error != null) return error;

        var equipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
        if (equipment == null)
            return NotFound($"Equipment with ID {equipmentId} not found");

        // Check ownership
        if (equipment.OwnerId != ownerId!.Value)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "You don't have permission to create readings for this equipment" });

        // Equipment stores no time series: the reading goes to Analytics through the event bus.
        // Invalid readings throw ArgumentException (400 ProblemDetails); bus failures surface as 5xx so the device retries.
        await _readingRecorder.RecordAsync(equipmentId, resource.Type, (double)resource.Value, resource.Unit,
            resource.Timestamp, resource.Status, HttpContext.RequestAborted);

        return Accepted(new { accepted = true });
    }

    /// <summary>
    /// Get equipment readings (delegated to Analytics)
    /// Convenience endpoint that redirects to Analytics API
    /// </summary>
    /// <param name="equipmentId">Equipment identifier</param>
    /// <param name="type">Type of readings</param>
    /// <returns>Redirect to Analytics endpoint</returns>
    ///
    /// 
    [HttpGet("{equipmentId:int}/readings")]
    [SwaggerOperation(
        Summary = "Get Equipment Readings",
        Description = "Redirects to Analytics API for reading queries.",
        OperationId = "GetEquipmentReadingsRedirect")]
    public ActionResult GetEquipmentReadings(
        int equipmentId,
        [FromQuery] string type = "all")
    {

        return Redirect($"/api/v1/analytics/equipments/{equipmentId}/readings?type={type}");
    }

    // ========== RENTAL EQUIPMENT ENDPOINTS ==========

    /// <summary>
    /// Publish equipment for rent in the marketplace (Providers only)
    /// </summary>
    [HttpPut("{equipmentId:int}/rental")]
    [SwaggerOperation(
        Summary = "Publish Equipment for Rent",
        Description = "Provider publishes equipment in the rental marketplace with monthly fee and availability period.",
        OperationId = "PublishEquipmentForRent")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment published successfully")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Invalid data or equipment already rented")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Only providers can publish equipment")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    public async Task<IActionResult> PublishEquipmentForRent(
        int equipmentId,
        [FromBody] PublishForRentResource resource)
    {
        try
        {
            // Verify user is a Provider
            var user = (User?)HttpContext.Items["User"];
            if (user == null)
                return Unauthorized(new { message = "User not authenticated" });

            var isProvider = await _profilesFacade.IsUserAProvider(user.Id);
            if (!isProvider)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "Only providers can publish equipment for rent" });

            var providerId = await _profilesFacade.FetchProviderIdByUserId(user.Id);
            if (providerId == 0)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "Provider profile not found" });

            // Verify equipment exists and belongs to provider
            var equipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
            if (equipment == null)
                return NotFound(new { message = "Equipment not found" });

            if (equipment.OwnerId != providerId || equipment.OwnerType != "Provider")
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "You can only publish your own equipment" });

            // Publish equipment
            var command = new PublishEquipmentForRentCommand(
                equipmentId,
                providerId,
                resource.StartDate,
                resource.EndDate,
                resource.MonthlyFee
            );

            var result = await _equipmentCommandService.Handle(command);
            if (result == null)
                return BadRequest(new { message = "Failed to publish equipment" });

            return Ok(new
            {
                success = true,
                message = "Equipment published for rent successfully",
                equipment = new
                {
                    id = result.Id,
                    name = result.Name,
                    monthlyFee = result.RentalInfo?.MonthlyFee,
                    availableFrom = result.RentalInfo?.StartDate,
                    availableUntil = result.RentalInfo?.EndDate
                }
            });
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<EquipmentsController>>()?.LogError(ex, "Request failed");
            return BadRequest(new { message = "The request could not be completed." });
        }
    }

    /// <summary>
    /// Remove equipment from rental marketplace (Providers only)
    /// </summary>
    [HttpDelete("{equipmentId:int}/rental")]
    [SwaggerOperation(
        Summary = "Unpublish Equipment from Rent",
        Description = "Provider removes equipment from the rental marketplace.",
        OperationId = "UnpublishEquipmentFromRent")]
    [SwaggerResponse(StatusCodes.Status200OK, "Equipment unpublished successfully")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Equipment is currently rented")]
    [SwaggerResponse(StatusCodes.Status403Forbidden, "Only providers can unpublish equipment")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    public async Task<IActionResult> UnpublishEquipmentFromRent(int equipmentId)
    {
        try
        {
            // Verify user is a Provider
            var user = (User?)HttpContext.Items["User"];
            if (user == null)
                return Unauthorized(new { message = "User not authenticated" });

            var isProvider = await _profilesFacade.IsUserAProvider(user.Id);
            if (!isProvider)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "Only providers can unpublish equipment" });

            var providerId = await _profilesFacade.FetchProviderIdByUserId(user.Id);
            if (providerId == 0)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "Provider profile not found" });

            // Verify equipment exists and belongs to provider
            var equipment = await _equipmentQueryService.Handle(new GetEquipmentByIdQuery(equipmentId));
            if (equipment == null)
                return NotFound(new { message = "Equipment not found" });

            if (equipment.OwnerId != providerId)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "You can only unpublish your own equipment" });

            // Unpublish equipment
            var command = new UnpublishEquipmentFromRentCommand(equipmentId, providerId);
            var result = await _equipmentCommandService.Handle(command);

            if (result == null)
                return BadRequest(new { message = "Failed to unpublish equipment" });

            return Ok(new
            {
                success = true,
                message = "Equipment removed from rental marketplace"
            });
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<EquipmentsController>>()?.LogError(ex, "Request failed");
            return BadRequest(new { message = "The request could not be completed." });
        }
    }
}
