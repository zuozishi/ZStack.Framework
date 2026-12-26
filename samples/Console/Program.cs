using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZStack.Configuration;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.AddZStackDirectoryDefaults();
builder.Services.AddOptions<ImportOptions>()
    .BindConfiguration("Import")
    .Validate(o => o.BatchSize is > 0 and <= 1000, "Import:BatchSize 必须介于 1 和 1000 之间。")
    .ValidateOnStart();

using var host = builder.Build();
try
{
    await host.StartAsync();
}
catch (OptionsValidationException)
{
    return 1;
}

try
{
    var options = host.Services.GetRequiredService<IOptions<ImportOptions>>().Value;
    var log = host.Services.GetRequiredService<ILogger<Program>>();
    log.LogInformation("每批处理 {BatchSize} 条记录", options.BatchSize);
    return 0;
}
finally
{
    await host.StopAsync();
}

internal sealed class ImportOptions
{
    public int BatchSize { get; set; }
}
