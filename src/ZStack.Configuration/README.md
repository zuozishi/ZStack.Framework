# ZStack.Configuration

把目录中的 JSON 和 INI 作为 .NET 宿主的启动默认值。通用宿主和 Web 应用都使用相同入口。

需要同时读取 `.yaml`、`.yml` 时，另装 `ZStack.Configuration.Yaml`，引入同名命名空间并将下方调用改为 `builder.AddZStackDirectoryDefaultsWithYaml()`。同一宿主只选一个入口。基础包不依赖 YAML 解析器。

```csharp
using Microsoft.Extensions.Hosting;
using ZStack.Configuration;

var builder = Host.CreateApplicationBuilder(args);
builder.AddZStackDirectoryDefaults();
```

默认相对于 `ContentRootPath` 查找以下目录。可通过 `builder.AddZStackDirectoryDefaults("settings")` 改名。

```text
Configuration/
  defaults/
    import.json
    logging.ini
  environments/
    Production/
      import.json
```

- 必须提供 `defaults`，当前环境目录可选。只读取顶层文件，跳过 `*.schema.json`。遇到其他格式、解析错误或同层重复键会失败。
- 按不区分大小写的完整配置键合并。当前环境覆盖目录基础值。数组按索引合并，建议在同一来源提供完整集合。
- 只补齐调用时缺少的键。原有配置源及显式 null 优先，调用后添加的配置源仍可覆盖默认值。
- 目录在启动时读取一次，不监视修改。相同目录重复注册不会刷新，不同目录冲突会报错。
- 发布时将配置目录一起复制，并确认进程的内容根目录。请使用受信任的配置路径和文件，敏感信息通过部署环境提供。
