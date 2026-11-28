using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using OsitoPolar.EquipmentService.Application.ACL.Services;
using OsitoPolar.Shared.Caching;
using Xunit;

namespace Equipment.Tests;

public class LookupCacheFacadeTests
{
    private sealed class CountingHandler(HttpStatusCode status, string body = "{\"id\":7}") : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    private static ProfilesHttpFacade Facade(CountingHandler h, LookupCache? c) =>
        new(new HttpClient(h) { BaseAddress = new Uri("http://profiles") }, NullLogger<ProfilesHttpFacade>.Instance, c);

    [Fact]
    public async Task Owner_lookup_hits_profiles_once_within_ttl()
    {
        var h = new CountingHandler(HttpStatusCode.OK);
        var f = Facade(h, new LookupCache(new MemoryCache(new MemoryCacheOptions())));
        Assert.Equal(7, await f.FetchOwnerIdByUserId(1));
        Assert.Equal(7, await f.FetchOwnerIdByUserId(1));
        Assert.Equal(1, h.Calls);
        Assert.Equal(7, await f.FetchOwnerIdByUserId(2)); // different key
        Assert.Equal(2, h.Calls);
    }

    [Fact]
    public async Task Missing_owner_is_negative_cached_short()
    {
        var h = new CountingHandler(HttpStatusCode.NotFound, "");
        var f = Facade(h, new LookupCache(new MemoryCache(new MemoryCacheOptions()), negativeTtl: TimeSpan.FromMilliseconds(80)));
        Assert.Equal(0, await f.FetchOwnerIdByUserId(9));
        Assert.Equal(0, await f.FetchOwnerIdByUserId(9));
        Assert.Equal(1, h.Calls);
        await Task.Delay(150);
        Assert.Equal(0, await f.FetchOwnerIdByUserId(9));
        Assert.Equal(2, h.Calls);
    }

    [Fact]
    public async Task Without_cache_every_call_goes_out()
    {
        var h = new CountingHandler(HttpStatusCode.OK);
        var f = Facade(h, null);
        await f.FetchOwnerIdByUserId(1); await f.FetchOwnerIdByUserId(1);
        Assert.Equal(2, h.Calls);
    }
}
