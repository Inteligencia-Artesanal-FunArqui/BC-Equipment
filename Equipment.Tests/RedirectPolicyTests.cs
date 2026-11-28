using OsitoPolar.EquipmentService.Shared.Infrastructure.Payments;
using Xunit;

namespace Equipment.Tests;

public class RedirectPolicyTests
{
    [Theory]
    [InlineData("https://app.example.com/rental/ok", true)]
    [InlineData("https://app.example.com.evil.io/x", false)]
    [InlineData("http://app.example.com/x", false)]
    [InlineData("//evil.io", false)]
    [InlineData("", false)]
    public void AllowListOnly(string url, bool allowed) =>
        Assert.Equal(allowed, new RedirectUrlPolicy(new[] { "https://app.example.com" }).IsAllowed(url));

    [Fact]
    public void IdempotencyKey_IsStablePerOperationEntityUser() =>
        Assert.Equal("rental-checkout:5:11:2", RentalCheckoutKey.For(equipmentId: 5, ownerId: 11, months: 2));
}
