# 从旧版 ZStack.Framework 迁移到 11.0 预览版

适用范围为旧 net10 分支迁往 rewrite 的 .NET 10 和 .NET 11 应用。新旧项目的启动、注册和 HTTP 行为有破坏性变化。请新建并行入口，保留旧应用的可部署产物和配置快照。两个版本中部分包同名，应放在独立项目里验证。

## 1. 建立对照

1. 固定旧包版本，记录可回放的成功与失败请求、响应头、JSON 时间、数据库路由、缓存键、消息订阅和定时任务。脱敏后再保存样例。按[模块对照表](../architecture/模块边界与迁移.md)标记实际使用的旧 API。
2. 使用仓库的 global.json 和 [验收命令](../../eng/README.md)构建本地包。按[双模板步骤](../../templates/README.md)安装同一版本，用 `dotnet new zstack-console` 或 `dotnet new zstack-webapi` 生成空项目。使用独立包缓存，逐个迁入业务服务。已有项目可只引用需要的包。
3. 先用 SQLite、内存缓存、关闭网络导出和消费的环境跑通，再连专用测试实例。切流前确认新旧写入方不会重复执行作业、消费消息或分配同一节点号。

## 2. 替换启动和作用域

移除 AppHostBuilder、Inject、UseZStackInject、AppStartup 与组件自动加载。将每个模块的 Load、ConfigureServices 改成显式注册函数，按原依赖顺序调用。将 Configure 拆为 Use 和 Map，写清认证、授权顺序。配置与注册放在 Build 前，启动校验要实际调用 StartAsync 或 RunAsync。

下面示例依赖 Microsoft.Extensions.Hosting、ZStack.Configuration.Yaml、ZStack.Options 和 ZStack.DependencyInjection。先在运行目录创建 `Configuration/defaults/import.yaml`，写入以下内容。宿主采用当前工作目录作为内容根，缺少 defaults 目录会导致启动失败。服务部署可像模板一样把 ContentRootPath 设为 AppContext.BaseDirectory 并复制配置。

```yaml
Import:
  BatchSize: 100
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ZStack.Configuration.Yaml;
using ZStack.DependencyInjection;
using ZStack.Options;

var builder = Host.CreateApplicationBuilder(args);
builder.AddZStackDirectoryDefaultsWithYaml();
builder.Services.AddZStackOptions<ImportOptions>("Import");
builder.Services.AddZStackServices(typeof(Importer).Assembly);
using var host = builder.Build();
await host.StartAsync();
try
{
    var factory = host.Services.GetRequiredService<IServiceScopeFactory>();
    await factory.UseZStackScopeAsync((sp, ct) =>
        sp.GetRequiredService<IImporter>().RunAsync(ct),
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
}
finally
{
    await host.StopAsync();
}

public sealed class ImportOptions
{
    [System.ComponentModel.DataAnnotations.Range(1, 1000)]
    public int BatchSize { get; set; } = 100;
}

public interface IImporter { Task RunAsync(CancellationToken token); }

[Injection(ServiceLifetime.Scoped, typeof(IImporter))]
public sealed class Importer(Microsoft.Extensions.Options.IOptions<ImportOptions> options) : IImporter
{
    public Task RunAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Console.WriteLine(options.Value.BatchSize);
        return Task.CompletedTask;
    }
}
```

默认用原生 AddScoped、AddSingleton、AddTransient。需要批量注册时可用 [ServiceDiscovery.Discover](../../src/ZStack.DependencyInjection/README.md) 先审查每个契约。旧 ISingleton、IScoped、ITransient 和 FirstInterface 不触发新注册。多个接口共享实例、开放泛型、键控服务或工厂请显式配置。删除静态 App 访问，注入 ILogger、IConfiguration 和所需服务。同步作用域调用 UseZStackScope，异步代码等待 UseZStackScopeAsync，避免捕获请求、DbContext 和作用域对象。

## 3. 配置、时间和工具

- 将原配置文件整理到 `Configuration/defaults` 与 `Configuration/environments/环境名`。宿主已有键优先，环境目录覆盖默认目录，避免同层冲突。只用 JSON/INI 时调用 AddZStackDirectoryDefaults，使用 [YAML](Configuration.Yaml.md) 时换成 WithYaml 入口。确认发布目录包含配置文件。
- [Options](Options.md) 按类型、名称、节路径注册，检查缺失、未知字段和错误格式。原 GetOtions 或 GetOptions 调用改为 IOptions、IOptionsSnapshot 或 IOptionsMonitor。命令行和日志都不要放生产凭据。
- [JSON 时间](Serialization.Json.md) 分别核对 MVC、Minimal API 和独立序列化器。选定 Unix 秒或毫秒、时区与精度，用旧客户端回放。前端可能丢失 long 精度，雪花 ID 建议以十进制字符串交换。
- 逐项核对 [Extensions](Extensions.md) 的转换和差异回写、[临时文件](IO.md) 的所有权、[计时](Diagnostics.md) 的取消和异常。旧 RefAsync 等临时包装可改成返回元组或结果对象。

## 4. Web 与接口契约

```csharp
using ZStack.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackProblemDetails();
var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.UseWebSockets();
// 启用认证的应用在这里按顺序加入认证和授权中间件。
app.MapControllers();
app.Run();
```

在路由匹配后使用 GetMetadata 获取端点元数据。IsWebSocketRequest 只认可实际握手，旧 /ws 路由需要显式映射。后台任务只接收业务参数。按[业务异常](Exceptions.md)、[统一响应](UnifyResult.md)、[OpenAPI 与 Scalar](OpenApi.md)逐端点切换。验证 400、401、403、404、500，保留 Location、文件下载和流式响应，检查生产环境文档访问策略。对外错误信息必须脱敏。

## 5. 数据与后台工作

| 模块 | 上线前核对 |
|---|---|
| [SqlSugar](SqlSugar.md) 与 [zstack-db](../../tools/ZStack.Database.Deploy/README.md) | 将自动建库、建表、播种拆到部署阶段。备份后按数据源执行 status、plan，再单独审批 apply。SQLite 试跑快照，服务端计划只检查待执行版本。核对租户、分表、事务和历史校验值 |
| [雪花 ID](../../src/ZStack.Ids/README.md) 与 [Redis 租约](../../src/ZStack.Ids.Redis/README.md) | 固定纪元与位宽，核对旧 ID 范围。分配独占 WorkerId，重启前确保时间超过旧节点末次发号时间。需要自动租约时隔离键空间，失租停止发号。SqlSugar 注入 SqlSugarLongIdGenerator |
| [缓存](Caching.md) 与 [查询缓存](SqlSugar.Caching.md) | 为环境、租户和序列化版本分配独立前缀。只缓存可共享结果。事务内绕过缓存，提交后调用 InvalidateQueryCacheAsync。失效失败重试失效操作，避免重复写入 |
| [EventBus](EventBus.md) | 对照消息类型、交换器、队列、订阅标识、重试与死信。验证幂等和停机后重新投递，按订阅逐组交接 |
| [Hangfire](Hangfire.md) | 区分作业登记、执行服务器和仪表板。检查旧任务类型能否反序列化、Cron、时区、队列和授权。旧任务排空后再移除旧程序集 |
| [轻推](QingTui.md)、[通讯录](QingTui.Directory.md)、[消息](QingTui.Messages.md) | 分离凭据缓存、回调、目录权限和发送权限。先用模拟传输验证签名、分页与错误映射 |
| [Serilog](Serilog.md) 与 [OpenTelemetry](OpenTelemetry.md) | 按宿主配置输出和脱敏，验证 TraceId、异常、任务作用域、指标和采样，明确配置后才导出 |

## 6. 放量与回滚

按只读流量、单个写入入口、消费者、定时作业的顺序分批切换。每次记录版本、配置摘要、数据库历史、队列积压和错误率，与旧版同窗口比较。出现跨租户、重复 ID、重复消费或契约破坏时立即停止新写入及任务，保留证据。确认旧版仍可读取新数据、迁移历史和消息后恢复旧入口。保留扩展列，禁止直接删除历史记录或重写已执行脚本。缓存切回旧前缀前核对数据时效，过期数据重新加载。已发布 NuGet 版本保持不变，通过新补丁版本修正。

[验收与版本管理](../../eng/README.md)区分新开发线的二进制兼容检查、模板生成测试与业务系统回放。旧版接口迁移仍需用上述业务样本验证。
