using System.Net.Http.Json;
using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;

namespace OsitoPolar.EquipmentService.Application.ACL.Services;

/// <summary>HTTP facade to the Analytics service. Failures are logged and surface as null so callers can fall back.</summary>
public class AnalyticsHttpFacade(HttpClient http, ILogger<AnalyticsHttpFacade> logger) : IAnalyticsContextFacade
{
    public async Task<AnalyticsMaintenanceForecast?> GetMaintenanceForecastAsync(int equipmentId, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync($"/api/v1/analytics/equipments/{equipmentId}/maintenance-forecast", ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Analytics maintenance-forecast for equipment {Equipment} returned {Status}", equipmentId, (int)response.StatusCode);
                return null;
            }
            return await response.Content.ReadFromJsonAsync<AnalyticsMaintenanceForecast>(
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Analytics unavailable for equipment {Equipment}", equipmentId);
            return null;
        }
    }
}
