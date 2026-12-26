using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ZStack.Caching;
using ZStack.Caching.Redis;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
var section = builder.Configuration.GetSection("Cache");
var redis = string.Equals(section["CacheType"], "Redis", StringComparison.OrdinalIgnoreCase);
if (redis)
{
    builder.Services.AddZStackRedisCache(builder.Configuration.GetConnectionString("Cache")
        ?? throw new InvalidOperationException("请提供 ConnectionStrings__Cache。"), section);
}
else
{
    builder.Services.AddZStackMemoryCache(section);
}

using var host = builder.Build();
var cache = host.Services.GetRequiredService<IZStackCache>();
var group = $"product:{Guid.NewGuid():N}";
var key = $"{group}:42";
var loads = 0;
Task<Product> Load(CancellationToken token)
{
    token.ThrowIfCancellationRequested();
    loads++;
    return Task.FromResult(new Product(42, "茶杯"));
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
var ct = timeout.Token;
var first = await cache.GetOrCreateAsync(key, Load, cancellationToken: ct);
var second = await cache.GetOrCreateAsync(key, Load, cancellationToken: ct);
var hit = await cache.GetAsync<Product>(key, ct);
var keys = await cache.SearchKeysAsync($"{group}:*", limit: 10, cancellationToken: ct);
if (keys.Count != 1 || keys[0] != key)
{
    return 1;
}
await cache.RemoveAsync(keys[0], ct);
var removed = await cache.GetAsync<Product>(key, ct);
if (loads != 1 || !hit.Found || first != second || hit.Value != first || hit.TimeToLive is null || removed.Found)
{
    return 1;
}
Console.WriteLine($"CacheDemo | {(redis ? "Redis" : "Memory")} loads={loads} hit=1 search={keys.Count} removed=1");
return 0;

internal sealed record Product(int Id, string Name);
