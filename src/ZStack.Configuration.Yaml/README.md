# ZStack.Configuration.Yaml

在 .NET 10 和 11 的通用宿主或 Web 应用中，从同一个目录加载 YAML、JSON 和 INI 启动默认值。安装本包后只调用一次 `AddZStackDirectoryDefaultsWithYaml`。仅需 JSON 和 INI 的应用继续使用 `ZStack.Configuration`。

```csharp
using Microsoft.Extensions.Hosting;
using ZStack.Configuration.Yaml;

var builder = Host.CreateApplicationBuilder(args);
builder.AddZStackDirectoryDefaultsWithYaml();
```

在内容根目录创建 `Configuration/defaults/orders.yaml`。也可以用 `builder.AddZStackDirectoryDefaultsWithYaml("settings")` 指定其他目录。

```yaml
Reports:
  Orders:
    Limit: 2
    OrderIds: [101, 102, 103]
```

在 `Configuration/environments/Development/orders.yml` 中仅提供开发环境的差异。

```yaml
Reports:
  Orders:
    Limit: 3
```

此时开发环境的 `Reports:Orders:Limit` 为 `3`。宿主已有的同名命令行参数或环境变量更优先。可选用 `ZStack.Options` 或 .NET 原生 Options 绑定 `Reports:Orders`。

## 加载与覆盖

- `defaults` 必须存在，当前环境目录可选。只读这两层的顶层文件，扩展名忽略大小写，跳过 `*.schema.json`。其他格式、无效文档或同层重复的完整键会使整个目录加载失败。
- 按不区分大小写的完整键合并。当前环境覆盖 `defaults`。只补齐调用时缺少的键，保留宿主显式提供的 null。后续配置源仍可覆盖这些默认值。
- 同一宿主重复指定相同目录、环境与格式只读取一次。更换目录、环境或混用 `AddZStackDirectoryDefaults()` 会报错。没有文件监视器，修改目录中的内容后需重启。
- 发布时将目录复制到应用的内容根目录。只从受信任的路径加载文件，凭据通过部署环境提供。错误可能包含文件名、位置和冲突键名，避免把敏感信息写入这些标识。

## 支持的 YAML

| 写法 | 配置结果 |
|---|---|
| 嵌套映射 | 以冒号连接各级键，如 `Reports:Orders:Limit` |
| 序列 | 从 0 开始编号，支持嵌套序列和映射，如 `Reports:Orders:OrderIds:0` |
| 省略值、未加引号的 `~`、`null`、`Null`、`NULL` | 显式 null |
| `"null"`、`''`、`0007`、日期和其他标量 | 保留为字符串，交给 .NET 配置绑定器转换 |
| 空映射 `{}`、空序列 `[]` | 对应键分别为 null 和空字符串，与 JSON 提供器一致 |

数组按索引合并，短数组、空集合与 null 都不会清除其他来源的子键。需要整体替换的集合请只从一个来源提供。

每个 YAML 文件必须是单文档，根节点为映射，映射和序列合计最多 64 层。键必须是非空标量，同一映射中忽略大小写后仍须唯一。键中不可包含冒号或控制字符。读取器只处理 YAML 语法事件，拒绝显式标签、锚点、别名、合并键 `<<` 和复杂键。
