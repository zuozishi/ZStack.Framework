using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.Options.Tests;

public sealed class OptionsExtensionsTests
{
    private static HostApplicationBuilder CreateBuilder() =>
        Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });

    [Fact]
    public async Task ExplicitPathOverridesAttributeAndTypeConventionsWithoutScanning()
    {
        var builder = CreateBuilder();
        builder.Configuration["Jobs:Import:BatchSize"] = "20";
        builder.Configuration["Jobs:Backup:BatchSize"] = "50";
        builder.Configuration["Import:BatchSize"] = "2";
        builder.Configuration["Retry:Count"] = "4";
        builder.Configuration["Limits:Count"] = "6";
        builder.Services
            .AddZStackOptions<ImportOptions>()
            .AddZStackOptions<ImportOptions>("Jobs:Backup", name: "backup")
            .AddZStackOptions<RetryOptions>()
            .AddZStackOptions<Limits>();

        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var services = host.Services;
        Assert.Equal(20, services.GetRequiredService<IOptions<ImportOptions>>().Value.BatchSize);
        Assert.Equal(50, services.GetRequiredService<IOptionsMonitor<ImportOptions>>().Get("backup").BatchSize);
        Assert.Equal(4, services.GetRequiredService<IOptions<RetryOptions>>().Value.Count);
        Assert.Equal(6, services.GetRequiredService<IOptions<Limits>>().Value.Count);
        Assert.Empty(services.GetServices<IValidateOptions<NotRegisteredOptions>>());
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MissingSectionsPreserveDefaultsAndNativeConfigurationRunsBeforeValidation()
    {
        var builder = CreateBuilder();
        builder.Configuration["Jobs:Import:BatchSize"] = "0";
        builder.Services.AddZStackOptions<ImportOptions>()
            .Configure<ImportOptions>(value => value.BatchSize += 2)
            .PostConfigure<ImportOptions>(value => value.BatchSize *= 4)
            .AddZStackOptions<ImportOptions>("Missing", name: "backup")
            .Configure<ImportOptions>("backup", value => value.BatchSize++);

        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<ImportOptions>>();
        Assert.Equal(8, monitor.CurrentValue.BatchSize);
        Assert.Equal(11, monitor.Get("backup").BatchSize);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void DuplicateRegistrationDoesNotAppendCollectionsOrDuplicateValidation()
    {
        var builder = CreateBuilder();
        builder.Configuration["Jobs:Import:Topics:0"] = "files";
        var services = builder.Services;
        services.AddKeyedSingleton("other", new object());
        Assert.Same(services, services.AddZStackOptions<ImportOptions>());
        services.AddZStackOptions<ImportOptions>("Backup", name: "A");
        var count = services.Count;

        services.AddZStackOptions<ImportOptions>("jobs:IMPORT", name: "");
        services.AddZStackOptions<ImportOptions>("backup", name: "A");
        Assert.Throws<InvalidOperationException>(() => services.AddZStackOptions<ImportOptions>("Other"));
        Assert.Throws<InvalidOperationException>(() => services.AddZStackOptions<ImportOptions>("Other", "A"));
        Assert.Equal(count, services.Count);

        services.AddZStackOptions<ImportOptions>("Other", name: "a");
        builder.Configuration["Backup:BatchSize"] = "35";
        builder.Configuration["Other:BatchSize"] = "50";
        using var host = builder.Build();
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<ImportOptions>>();
        Assert.Equal("files", Assert.Single(monitor.CurrentValue.Topics));
        Assert.Equal(35, monitor.Get("A").BatchSize);
        Assert.Equal(50, monitor.Get("a").BatchSize);
        Assert.Equal(3, host.Services.GetServices<IValidateOptions<ImportOptions>>().Count());
        Assert.Equal(3, host.Services.GetServices<IOptionsChangeTokenSource<ImportOptions>>().Count());
    }

    [Fact]
    public void ReloadAndScopedSnapshotsRespectTheCurrentHostAndName()
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.Configuration["Jobs:Import:BatchSize"] = "11";
        second.Configuration["Other:BatchSize"] = "22";
        first.Services.AddZStackOptions<ImportOptions>(name: "reader");
        second.Services.AddZStackOptions<ImportOptions>("Other", name: "reader");
        using var hostA = first.Build();
        using var hostB = second.Build();
        using var scope = hostA.Services.CreateScope();
        var original = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<ImportOptions>>();
        var monitor = hostA.Services.GetRequiredService<IOptionsMonitor<ImportOptions>>();
        Assert.Equal(11, original.Get("reader").BatchSize);
        Assert.Equal(11, monitor.Get("reader").BatchSize);

        first.Configuration["Jobs:Import:BatchSize"] = "33";
        ((IConfigurationRoot)first.Configuration).Reload();

        Assert.Equal(33, monitor.Get("reader").BatchSize);
        Assert.Equal(11, original.Get("reader").BatchSize);
        using var next = hostA.Services.CreateScope();
        Assert.Equal(33, next.ServiceProvider.GetRequiredService<IOptionsSnapshot<ImportOptions>>().Get("reader").BatchSize);
        Assert.Equal(22, hostB.Services.GetRequiredService<IOptionsMonitor<ImportOptions>>().Get("reader").BatchSize);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(" ", null)]
    [InlineData(":Job", null)]
    [InlineData("Job:", null)]
    [InlineData("Job::Import", null)]
    [InlineData("Job: Import", null)]
    [InlineData("Job\nName", null)]
    [InlineData("Job", " ")]
    [InlineData("Job", " name")]
    [InlineData("Job", "my\rname")]
    public void InvalidPathsAndNamesFailBeforeRegistration(string path, string? name)
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddZStackOptions<ImportOptions>(path, name));
        Assert.Empty(services);
    }

    [Theory]
    [InlineData(null, "Jobs:Import:BatchSize", "0", "Jobs:Import:BatchSize", "数据注解")]
    [InlineData("east", "Jobs:Import:BatchSize", "101", "Jobs:Import:BatchSize", "数据注解")]
    [InlineData("east", "Jobs:Import:BatchSize", "raw-secret", "Jobs:Import:BatchSize", "绑定")]
    [InlineData("west", "Jobs:Import:Unknown", "raw-secret", "Jobs:Import", "未知字段")]
    [InlineData(null, "Jobs:Import", "raw-secret", "Jobs:Import", "对象配置节")]
    public async Task FailsAtStartupWithoutExposingBinderOrAnnotationValues(
        string? name, string key, string value, string path, string category)
    {
        var builder = CreateBuilder();
        builder.Configuration[key] = value;
        builder.Services.AddZStackOptions<ImportOptions>(name: name);
        using var host = builder.Build();

        var error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal(name ?? string.Empty, error.OptionsName);
        Assert.Equal(typeof(ImportOptions), error.OptionsType);
        Assert.Contains(path, error.Message);
        Assert.Contains(category, error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task MissingRequiredValuesInNestedObjectsFailOnlyForTheRegisteredName()
    {
        var builder = CreateBuilder();
        builder.Configuration["Active:Account:Key"] = "provided";
        builder.Services.AddZStackOptions<ClientOptions>("Active");
        builder.Services.AddZStackOptions<ClientOptions>("Missing", "secondary");
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal("secondary", error.OptionsName);
        Assert.Contains("Missing:Account", error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
        Assert.Equal("provided", host.Services.GetRequiredService<IOptions<ClientOptions>>().Value.Account.Key);
    }

    [Fact]
    public async Task ValidatesAnnotatedCollectionItemsAndHidesInvalidFieldsOnReload()
    {
        var builder = CreateBuilder();
        builder.Configuration["Groups:Members:0:Key"] = "valid";
        builder.Services.AddZStackOptions<GroupOptions>("Groups");
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<GroupOptions>>();
        Assert.Equal("valid", Assert.Single(monitor.CurrentValue.Members).Key);

        builder.Configuration["Groups:Members:0:Key"] = "";
        var reload = Assert.Throws<AggregateException>(() => ((IConfigurationRoot)builder.Configuration).Reload());
        Assert.Contains("Groups:Members", reload.ToString());
        Assert.DoesNotContain("raw-secret", reload.ToString());
        var access = Assert.Throws<OptionsValidationException>(() => monitor.CurrentValue);
        Assert.DoesNotContain("raw-secret", access.ToString());

        builder.Configuration["Groups:Members:0:Key"] = "fixed";
        ((IConfigurationRoot)builder.Configuration).Reload();
        Assert.Equal("fixed", Assert.Single(monitor.CurrentValue.Members).Key);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("raw-secret")]
    [InlineData("throw-raw-secret")]
    public async Task CustomValidationMessagesAndExceptionsAreRedactedAtStartupAndOnAccess(string value)
    {
        var builder = CreateBuilder();
        builder.Configuration["Sensitive:Value"] = value;
        builder.Services.AddZStackOptions<SensitiveOptions>();
        using var host = builder.Build();

        var startup = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        var access = Assert.Throws<OptionsValidationException>(() =>
            host.Services.GetRequiredService<IOptions<SensitiveOptions>>().Value);
        foreach (var error in new[] { startup, access })
        {
            Assert.Contains("Sensitive", error.Message);
            Assert.DoesNotContain("raw-secret", error.ToString());
            Assert.Null(error.InnerException);
        }
    }

#if NET11_0_OR_GREATER
    [Fact]
    public async Task StartupAlsoValidatesAsynchronousAnnotationsWithoutExposingTheirMessages()
    {
        var builder = CreateBuilder();
        builder.Configuration["Async:Key"] = "raw-secret";
        builder.Services.AddZStackOptions<AsyncOptions>();
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Async:Key", error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
    }

    private sealed class AsyncOptions
    {
        [AsyncCheck]
        public string? Key { get; set; }
    }

    private sealed class AsyncCheckAttribute : AsyncValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
            ValidationResult.Success;

        protected override Task<ValidationResult?> IsValidAsync(
            object? value, ValidationContext validationContext, CancellationToken cancellationToken) =>
            Task.FromResult<ValidationResult?>(new ValidationResult(value?.ToString(), [nameof(AsyncOptions.Key)]));
    }
#endif

    [OptionsSection("Jobs:Import")]
    private sealed class ImportOptions
    {
        [Range(1, 100, ErrorMessage = "raw-secret")]
        public int BatchSize { get; set; } = 10;
        public List<string> Topics { get; set; } = [];
    }

    private sealed class RetryOptions
    {
        public int Count { get; set; }
    }

    private sealed class Limits
    {
        public int Count { get; set; }
    }

    [OptionsSection("NeverRegistered")]
    private sealed class NotRegisteredOptions
    {
        [Required]
        public string? RequiredValue { get; set; }
    }

    private sealed class ClientOptions
    {
        [ValidateObjectMembers]
        public AccountOptions Account { get; set; } = new();
    }

    private sealed class GroupOptions
    {
        [ValidateEnumeratedItems]
        public List<AccountOptions> Members { get; set; } = [];
    }

    private sealed class AccountOptions
    {
        [Required(ErrorMessage = "raw-secret")]
        public string? Key { get; set; }
    }

    private sealed class SensitiveOptions : IValidatableObject
    {
        public string Value { get; set; } = "";

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (Value.StartsWith("throw-", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(Value);
            }
            yield return new ValidationResult(Value, [Value]);
        }
    }
}
