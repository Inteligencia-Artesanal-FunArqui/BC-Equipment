namespace OsitoPolar.EquipmentService.Shared.Interfaces.ACL;

public record AnalyticsRiskFactor(string Feature, double Value, double Contribution, string Description);
public record AnalyticsModelRef(string Kind, int Version);

/// <summary>Analytics GET /api/v1/analytics/equipments/{id}/maintenance-forecast (camelCase JSON).</summary>
public record AnalyticsMaintenanceForecast(
    double RiskScore, string RiskLevel, int PredictedWindowDays, IReadOnlyList<AnalyticsRiskFactor> TopFactors,
    string RecommendedAction, AnalyticsModelRef Model, bool InsufficientData);

/// <summary>Equipment -> Analytics (service token). Returns null when Analytics cannot answer.</summary>
public interface IAnalyticsContextFacade
{
    Task<AnalyticsMaintenanceForecast?> GetMaintenanceForecastAsync(int equipmentId, CancellationToken ct = default);
}
