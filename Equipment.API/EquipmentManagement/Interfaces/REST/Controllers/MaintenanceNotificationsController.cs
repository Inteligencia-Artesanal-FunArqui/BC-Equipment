using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Pipeline.Middleware;
using OsitoPolar.EquipmentService.Shared.Infrastructure.Tokens.JWT.Services;
using Swashbuckle.AspNetCore.Annotations;
using OsitoPolar.EquipmentService.Domain.Repositories;
using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;
using OsitoPolar.EquipmentService.Application.Internal.MaintenanceForecasting;

namespace OsitoPolar.EquipmentService.Interfaces.REST.Controllers;

/// <summary>
/// Controller for maintenance forecast and reminder notifications
/// </summary>
/// <remarks>
/// PHASE 2: Using [AllowAnonymous] for inter-service communication
/// Authentication will be handled by API Gateway in Phase 3
/// </remarks>
[ApiController]
[Route("api/v1/maintenance-notifications")]
[Produces(MediaTypeNames.Application.Json)]
[SwaggerTag("Maintenance Forecast Notifications")]
public class MaintenanceNotificationsController : ControllerBase
{
    private readonly IEquipmentRepository _equipmentRepository;
    private readonly INotificationContextFacade _notificationFacade;
    private readonly ILogger<MaintenanceNotificationsController> _logger;
    private readonly MaintenanceForecastService _forecast;

    public MaintenanceNotificationsController(
        IEquipmentRepository equipmentRepository,
        INotificationContextFacade notificationFacade,
        ILogger<MaintenanceNotificationsController> logger,
        MaintenanceForecastService forecast)
    {
        _forecast = forecast;
        _equipmentRepository = equipmentRepository;
        _notificationFacade = notificationFacade;
        _logger = logger;
    }

    /// <summary>
    /// Check all equipment and send maintenance reminder notifications
    /// </summary>
    /// <remarks>
    /// This endpoint checks all active equipment and sends notifications to owners
    /// when maintenance is due within the next 7 days.
    ///
    /// This can be called:
    /// - Manually via API
    /// - By a scheduled job/cron
    /// - By a frontend scheduler
    /// </remarks>
    [RequireRoles(Roles.Service, Roles.Admin)]
    [HttpPost("check-and-notify")]
    [SwaggerOperation(
        Summary = "Check Equipment Maintenance and Send Reminders",
        Description = "Checks all equipment for upcoming maintenance and sends notification reminders to owners",
        OperationId = "CheckAndNotifyMaintenance")]
    [SwaggerResponse(StatusCodes.Status200OK, "Maintenance check completed")]
    [SwaggerResponse(StatusCodes.Status500InternalServerError, "Error during maintenance check")]
    public async Task<IActionResult> CheckAndNotifyMaintenance()
    {
        try
        {
            _logger.LogInformation("Starting maintenance forecast check at {Time}", DateTime.UtcNow);

            // Get all active equipment
            var allEquipment = await _equipmentRepository.ListAsync();
            var activeEquipment = allEquipment
                .Where(e => e.Status == Domain.Model.ValueObjects.EEquipmentStatus.Active)
                .ToList();

            _logger.LogInformation("Found {Count} active equipment to check", activeEquipment.Count);

            var notificationsSent = 0;
            var equipmentChecked = 0;

            foreach (var equipment in activeEquipment)
            {
                equipmentChecked++;

                // Analytics ML risk (rule fallback inside Analytics; installation+90d only if Analytics is unreachable)
                var forecast = await _forecast.BuildAsync(equipment.Id, equipment.Name, equipment.InstallationDate, HttpContext.RequestAborted);
                var reminder = MaintenanceForecastService.ReminderFor(forecast);
                _logger.LogDebug("Equipment {EquipmentId} ({Name}): source {Source}, status {Status}", equipment.Id, equipment.Name, forecast.Source, forecast.Status);
                if (reminder is null) continue;

                await _notificationFacade.CreateInAppNotification(equipment.OwnerId, reminder.Title, reminder.Message);
                notificationsSent++;
                _logger.LogInformation("Sent maintenance reminder for equipment {EquipmentId} to owner {OwnerId} (source {Source}, status {Status})",
                    equipment.Id, equipment.OwnerId, forecast.Source, forecast.Status);
            }

            _logger.LogInformation(
                "Maintenance check completed. Checked {Checked} equipment, sent {Sent} notifications",
                equipmentChecked, notificationsSent);

            return Ok(new
            {
                success = true,
                message = "Maintenance forecast check completed",
                equipmentChecked,
                notificationsSent,
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during maintenance forecast check");
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                success = false,
                message = "Error during maintenance check"
            });
        }
    }

    /// <summary>
    /// Get maintenance forecast for specific equipment
    /// </summary>
    [HttpGet("forecast/{equipmentId:int}")]
    [SwaggerOperation(
        Summary = "Get Maintenance Forecast for Equipment",
        Description = "Maintenance risk from the Analytics ML model (falls back to installation date + 90 days only when Analytics is unavailable; see the source field)",
        OperationId = "GetMaintenanceForecast")]
    [SwaggerResponse(StatusCodes.Status200OK, "Forecast retrieved")]
    [SwaggerResponse(StatusCodes.Status404NotFound, "Equipment not found")]
    public async Task<IActionResult> GetMaintenanceForecast(int equipmentId)
    {
        try
        {
            var equipment = await _equipmentRepository.FindByIdAsync(equipmentId);
            if (equipment == null)
                return NotFound(new { message = "Equipment not found" });

            // Prediction comes from Analytics (ML risk model); legacy installation+90d rule only if Analytics is unreachable.
            var result = await _forecast.BuildAsync(equipment.Id, equipment.Name, equipment.InstallationDate, HttpContext.RequestAborted);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting maintenance forecast for equipment {EquipmentId}", equipmentId);
            return BadRequest(new { message = "The request could not be completed." });
        }
    }
}
