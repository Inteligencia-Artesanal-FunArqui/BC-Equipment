namespace OsitoPolar.EquipmentService.Shared.Infrastructure.Payments;

/// <summary>
/// Allow-list of origins accepted for checkout success/cancel URLs
/// (config: Payments:AllowedRedirectOrigins). Prevents using our Stripe account for open redirects.
/// </summary>
public class RedirectUrlPolicy
{
    private readonly HashSet<string> _origins;

    public RedirectUrlPolicy(IEnumerable<string> origins)
    {
        _origins = origins
            .SelectMany(o => (o ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(o => o.TrimEnd('/').ToLowerInvariant())
            .ToHashSet();
    }

    public string? DefaultOrigin => _origins.FirstOrDefault();

    public bool IsAllowed(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        var origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        return _origins.Contains(origin);
    }
}

/// <summary>Stripe idempotency key for a rental checkout: (operation, entity, user, months).</summary>
public static class RentalCheckoutKey
{
    public static string For(int equipmentId, int ownerId, int months) => $"rental-checkout:{equipmentId}:{ownerId}:{months}";
}
