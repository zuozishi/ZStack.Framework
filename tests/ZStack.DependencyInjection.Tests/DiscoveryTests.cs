using Microsoft.Extensions.DependencyInjection;

namespace ZStack.DependencyInjection.Tests;

public class DiscoveryTests
{
    public interface IService;
    [Injection(ServiceLifetime.Scoped, typeof(IService))]
    public sealed class Probe : IService, IAsyncDisposable
    {
        public bool Released { get; private set; }
        public ValueTask DisposeAsync() { Released = true; return default; }
    }

    [Injection(ServiceLifetime.Singleton)]
    public sealed class Shared;

    [Fact]
    public void ExplicitBoundaryAndConflict()
    {
        var assembly = typeof(Probe).Assembly;
        Assert.Throws<ArgumentException>(() => ServiceDiscovery.Discover());
        Assert.Empty(ServiceDiscovery.Discover(typeof(InjectionAttribute).Assembly));
        var services = new ServiceCollection().AddTransient<Shared>();
        Assert.Throws<InvalidOperationException>(() => services.AddZStackServices(assembly));
        Assert.Single(services);
        using var host = new ServiceCollection().AddZStackServices(assembly, assembly)
            .AddZStackServices(assembly).BuildServiceProvider();
        using var other = new ServiceCollection().AddZStackServices(assembly).BuildServiceProvider();
        Assert.NotSame(host.GetRequiredService<Shared>(), other.GetRequiredService<Shared>());
        host.GetRequiredService<IServiceScopeFactory>().UseZStackScope(sp =>
            Assert.Same(host.GetRequiredService<Shared>(), sp.GetRequiredService<Shared>()));
    }

    [Fact]
    public async Task ReleaseOnFailure()
    {
        await using var host = new ServiceCollection().AddZStackServices(typeof(Probe).Assembly).BuildServiceProvider(true);
        var factory = host.GetRequiredService<IServiceScopeFactory>();
        Probe? probe = null;
        await Assert.ThrowsAsync<FormatException>(() => factory.UseZStackScopeAsync((sp, token) =>
        {
            probe = (Probe)Assert.Single(sp.GetServices<IService>());
            Assert.Same(probe, sp.GetRequiredService<IService>());
            return Task.FromException(new FormatException());
        }, TestContext.Current.CancellationToken));
        Assert.True(probe!.Released);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            factory.UseZStackScopeAsync((_, _) => throw new FormatException(), new CancellationToken(true)));
    }
}
