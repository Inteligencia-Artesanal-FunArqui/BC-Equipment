using OsitoPolar.EquipmentService.Application.Internal.MaintenanceForecasting;
using OsitoPolar.EquipmentService.Shared.Interfaces.ACL;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Equipment.Tests;

public class MaintenanceForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    private sealed class FakeAnalytics(Func<AnalyticsMaintenanceForecast?> result) : IAnalyticsContextFacade
    {
        public int Calls;
        public Task<AnalyticsMaintenanceForecast?> GetMaintenanceForecastAsync(int equipmentId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(result());
        }
    }

    private static MaintenanceForecastService Svc(FakeAnalytics a) => new(a, new Clock(), NullLogger<MaintenanceForecastService>.Instance);

    private static AnalyticsMaintenanceForecast Forecast(string level, double score, int window, string kind = "ml", bool insufficient = false) =>
        new(score, level, window, [new AnalyticsRiskFactor("TempStd", 3.2, 0.4, "High variability")], "Do the thing", new AnalyticsModelRef(kind, 3), insufficient);

    [Fact]
    public async Task UsesAnalyticsModel_AndDoesNotApplyTheConstant90DayRule()
    {
        var install = Now.AddDays(-10);          // 90-day rule would say "ok, due in 80 days"
        var r = await Svc(new FakeAnalytics(() => Forecast("critical", 0.93, 7))).BuildAsync(5, "Freezer A", install);
        Assert.Equal("analytics", r.Source);
        Assert.Equal("overdue", r.Status);
        Assert.Equal(7, r.DaysUntilMaintenance);
        Assert.Equal(Now.AddDays(7), r.NextMaintenanceDue);
        Assert.Equal(0.93, r.RiskScore);
        Assert.Equal("ml", r.Model!.Kind);
        Assert.Single(r.TopFactors);
    }

    [Theory]
    [InlineData("low", "ok", false)]
    [InlineData("moderate", "due_soon", true)]
    [InlineData("high", "due_soon", true)]
    [InlineData("critical", "overdue", true)]
    public async Task MapsRiskLevelToStatus(string level, string status, bool hasDueDate)
    {
        var r = await Svc(new FakeAnalytics(() => Forecast(level, 0.5, 14))).BuildAsync(1, "X", Now.AddDays(-400));
        Assert.Equal(status, r.Status);
        Assert.Equal(hasDueDate, r.NextMaintenanceDue != null);
    }

    [Fact]
    public async Task InsufficientData_IsReportedAsUnknown_NotAsTheOldRule()
    {
        var r = await Svc(new FakeAnalytics(() => Forecast("low", 0, 0, "rule_based", insufficient: true))).BuildAsync(1, "X", Now.AddDays(-400));
        Assert.Equal("analytics", r.Source);
        Assert.Equal("unknown", r.Status);
        Assert.Null(r.NextMaintenanceDue);
        Assert.True(r.InsufficientData);
    }

    [Fact]
    public async Task AnalyticsUnavailable_FallsBackToTheInstallationRule_AndSaysSo()
    {
        var r = await Svc(new FakeAnalytics(() => null)).BuildAsync(1, "X", Now.AddDays(-100));
        Assert.Equal("fallback_rule", r.Source);
        Assert.Equal("overdue", r.Status);
        Assert.Equal(Now.AddDays(-100).AddDays(90), r.NextMaintenanceDue);
        Assert.Equal(-10, r.DaysUntilMaintenance);
    }

    [Fact]
    public async Task AnalyticsThrowing_FallsBack()
    {
        var r = await Svc(new FakeAnalytics(() => throw new HttpRequestException("down"))).BuildAsync(1, "X", Now.AddDays(-10));
        Assert.Equal("fallback_rule", r.Source);
        Assert.Equal("ok", r.Status);
    }
}

public class MaintenanceReminderTests
{
    private static MaintenanceForecastResult R(string source, string status, int? days, string? level = null) =>
        new(1, "Freezer A", source, status, null, days, null, level, null, [], null, null, false, null, null);

    [Theory]
    [InlineData("analytics", "ok", null, "low")]
    [InlineData("analytics", "unknown", null, null)]
    [InlineData("fallback_rule", "ok", 40, null)]
    public void No_reminder_when_not_due(string source, string status, int? days, string? level) =>
        Assert.Null(MaintenanceForecastService.ReminderFor(R(source, status, days, level)));

    [Fact]
    public void Critical_model_risk_sends_urgent_reminder()
    {
        var m = MaintenanceForecastService.ReminderFor(R("analytics", "overdue", 7, "critical"));
        Assert.NotNull(m);
        Assert.Contains("urgent", m!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Freezer A", m.Message);
    }

    [Fact]
    public void Moderate_model_risk_mentions_the_window()
    {
        var m = MaintenanceForecastService.ReminderFor(R("analytics", "due_soon", 12, "moderate"));
        Assert.Contains("12 days", m!.Message);
    }

    [Theory]
    [InlineData(0, "overdue")]
    [InlineData(-5, "overdue")]
    public void Fallback_rule_keeps_overdue_message(int days, string status)
    {
        var m = MaintenanceForecastService.ReminderFor(R("fallback_rule", status, days));
        Assert.Contains("overdue", m!.Message);
    }

    [Fact]
    public void Fallback_rule_due_soon_mentions_days()
    {
        var m = MaintenanceForecastService.ReminderFor(R("fallback_rule", "due_soon", 5));
        Assert.Contains("due in 5 days", m!.Message);
    }
}
