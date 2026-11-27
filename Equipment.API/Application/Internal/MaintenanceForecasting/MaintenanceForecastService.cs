using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;

namespace OsitoPolar.EquipmentService.Application.Internal.MaintenanceForecasting;

public record MaintenanceForecastResult(
    int EquipmentId, string EquipmentName, string Source, string Status, DateTimeOffset? NextMaintenanceDue, int? DaysUntilMaintenance,
    double? RiskScore, string? RiskLevel, int? PredictedWindowDays, IReadOnlyList<AnalyticsRiskFactor> TopFactors, string? RecommendedAction,
    AnalyticsModelRef? Model, bool InsufficientData, DateTimeOffset? LastMaintenanceDate, int? MaintenanceIntervalDays);

/// <summary>
/// Maintenance forecast for one equipment. The prediction comes from Analytics (ML risk model, rule fallback inside Analytics).
/// Only when Analytics cannot be reached does it fall back to the legacy "installation date + 90 days" rule, and says so.
/// </summary>
public class MaintenanceForecastService(IAnalyticsContextFacade analytics, TimeProvider clock, ILogger<MaintenanceForecastService> logger)
{
    public const int FallbackIntervalDays = 90;
    public const int ReminderThresholdDays = 7;

    public async Task<MaintenanceForecastResult> BuildAsync(int equipmentId, string name, DateTimeOffset installationDate, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        AnalyticsMaintenanceForecast? f = null;
        try { f = await analytics.GetMaintenanceForecastAsync(equipmentId, ct); }
        catch (Exception ex) { logger.LogWarning(ex, "Analytics forecast failed for equipment {Equipment}", equipmentId); }

        if (f is null) return Fallback(equipmentId, name, installationDate, now);

        if (f.InsufficientData)
            return new(equipmentId, name, "analytics", "unknown", null, null, f.RiskScore, f.RiskLevel, f.PredictedWindowDays, f.TopFactors,
                f.RecommendedAction, f.Model, true, null, null);

        var status = f.RiskLevel switch { "critical" => "overdue", "high" or "moderate" => "due_soon", _ => "ok" };
        DateTimeOffset? due = f.RiskLevel == "low" ? null : now.AddDays(f.PredictedWindowDays);
        int? days = f.RiskLevel == "low" ? null : f.PredictedWindowDays;
        return new(equipmentId, name, "analytics", status, due, days, f.RiskScore, f.RiskLevel, f.PredictedWindowDays, f.TopFactors,
            f.RecommendedAction, f.Model, false, null, null);
    }

    public record MaintenanceReminder(string Title, string Message);

    /// <summary>Decides whether the owner should be notified for a forecast, and with which text. Null = nothing to send.</summary>
    public static MaintenanceReminder? ReminderFor(MaintenanceForecastResult r)
    {
        const string title = "Maintenance Reminder";
        if (r.Status is not ("overdue" or "due_soon")) return null;
        if (r.Source == "analytics")
            return r.RiskLevel == "critical"
                ? new(title, $"Maintenance urgently needed for {r.EquipmentName} (risk: critical)")
                : new(title, $"Maintenance recommended within {r.DaysUntilMaintenance} days for {r.EquipmentName}");
        return r.DaysUntilMaintenance is null or <= 0
            ? new(title, $"Maintenance overdue for {r.EquipmentName}")
            : new(title, $"Maintenance due in {r.DaysUntilMaintenance} days for {r.EquipmentName}");
    }

    private static MaintenanceForecastResult Fallback(int id, string name, DateTimeOffset install, DateTimeOffset now)
    {
        var due = install.AddDays(FallbackIntervalDays);
        var days = (int)(due - now).TotalDays;
        var status = days < 0 ? "overdue" : days <= ReminderThresholdDays ? "due_soon" : "ok";
        return new(id, name, "fallback_rule", status, due, days, null, null, null, [], null, null, false, install, FallbackIntervalDays);
    }
}
