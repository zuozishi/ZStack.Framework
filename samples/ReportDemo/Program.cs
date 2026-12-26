using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZStack.Configuration.Yaml;
using ZStack.Diagnostics;
using ZStack.IO;
using ZStack.Options;

// 只读示例随包发布的目录与显式命令行参数，不受当前工作目录中的配置影响。
var config = new ConfigurationManager();
config.AddCommandLine(args);
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Configuration = config,
    ContentRootPath = AppContext.BaseDirectory,
    EnvironmentName = config["environment"] ?? Environments.Production,
    DisableDefaults = true
});
builder.AddZStackDirectoryDefaultsWithYaml();
builder.Services.AddZStackOptions<OrderReportOptions>();
builder.Logging.AddSimpleConsole(o => o.SingleLine = true).AddFilter("Microsoft", LogLevel.None);

using var host = builder.Build();
try
{
    await host.StartAsync();
}
catch (OptionsValidationException)
{
    Console.Error.WriteLine("ReportDemo | invalid Reports:Orders");
    return 2;
}

try
{
    var options = host.Services.GetRequiredService<IOptions<OrderReportOptions>>().Value;
    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    var stop = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
    var count = await logger.MeasureAsync("report.orders", async token =>
    {
        var separator = options.Format == "csv" ? ',' : '\t';
        var rows = options.OrderIds.Take(options.Limit).Select((id, index) => $"{index + 1}{separator}{id}");
        var report = string.Join('\n', rows);

        await using var file = await TempFile.CreateTextAsync(report, cancellationToken: token);
        var content = await file.ReadAllTextAsync(token);
        if (content != report)
        {
            throw new InvalidDataException("报表内容不完整。");
        }
        return content.Split('\n').Length;
    }, cancellationToken: stop);
    Console.WriteLine($"ReportDemo | format={options.Format} rows={count}");
    return 0;
}
finally
{
    await host.StopAsync();
}

[OptionsSection("Reports:Orders")]
internal sealed class OrderReportOptions
{
    [Range(1, 100)]
    public int Limit { get; set; }

    [Required, RegularExpression("csv|tsv")]
    public string Format { get; set; } = "";

    [Required, MinLength(1)]
    public int[] OrderIds { get; set; } = [];
}
