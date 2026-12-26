using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>宿主启动时绑定的 SqlSugar 配置。</summary>
public sealed class DbConnectionOptions
{
    /// <summary>默认数据源名。查找时区分大小写。</summary>
    public const string Main = "Main";

    /// <summary>单条命令的超时秒数。</summary>
    public int CommandTimeOut { get; set; } = 30;

    /// <summary>每个数据源使用独立的连接配置。</summary>
    public List<DbConnectionConfig> ConnectionConfigs { get; set; } = [];

    /// <summary>由应用通过 Configure 设置。在新客户端交给调用方前执行一次。</summary>
    public Action<SqlSugarClient>? ConfigureClient { get; set; }
}

/// <summary>单个数据库的运行时配置。连接字符串应由部署环境提供。</summary>
public sealed class DbConnectionConfig
{
    /// <summary>只有一项时可省略，默认使用 Main。</summary>
    public string? ConfigId { get; set; }

    /// <summary>必须显式选择数据库类型，并在应用中引用对应驱动。</summary>
    public DbType? DbType { get; set; }

    /// <summary>供数据库驱动使用的连接字符串。</summary>
    public string? ConnectionString { get; set; }

    /// <summary>默认在命令完成后关闭连接，事务期间由 SqlSugar 保持连接。</summary>
    public bool IsAutoCloseConnection { get; set; } = true;

    /// <summary>实体映射设置。</summary>
    public DbSettings DbSettings { get; set; } = new();

    /// <summary>当前数据源的对象写入与慢命令设置。</summary>
    public AopSettings AopSettings { get; set; } = new();
}

/// <summary>只影响运行时映射，不执行结构变更。</summary>
public sealed class DbSettings
{
    /// <summary>将标有 SugarTable 或 SugarColumn 且没有显式名称的标识符转换为下划线命名。</summary>
    public bool EnableUnderLine { get; set; }
}

/// <summary>显式选择需要自动赋值的字段与慢命令阈值。所有行为默认关闭。</summary>
public sealed class AopSettings
{
    /// <summary>为缺失值的非自增 long、Guid 和 string 主键生成标识。long 需要注册 SqlSugarLongIdGenerator。</summary>
    public bool EnableIdAutoFill { get; set; }

    /// <summary>创建时间的 CLR 属性名。对象插入时补空值，对象更新时忽略。</summary>
    public List<string> CreateTimeFields { get; set; } = [];

    /// <summary>更新时间的 CLR 属性名。对象插入时补空值，对象更新时刷新。</summary>
    public List<string> UpdateTimeFields { get; set; } = [];

    /// <summary>达到阈值时按 Warning 级别记录脱敏命令日志并标记追踪。</summary>
    public bool EnableSlowSqlLog { get; set; }

    /// <summary>慢命令阈值，单位毫秒，必须大于零。</summary>
    public long SlowSqlTime { get; set; } = 5000;
}

internal sealed class ConnectionOptionsSetup(string path) : IValidateOptions<DbConnectionOptions>
{
    public static void Bind(IConfigurationSection section, DbConnectionOptions options)
    {
        try
        {
            section.Bind(options, config => config.ErrorOnUnknownConfiguration = true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or ArgumentException)
        {
            // 绑定器的内部异常可能包含配置原值，不能直接带进日志。
            throw new OptionsValidationException(Options.DefaultName, typeof(DbConnectionOptions),
                [$"{section.Path} 包含未知字段或无效类型。请检查 CommandTimeOut、ConnectionConfigs 及旧版初始化开关。"]);
        }
    }

    public static void Defaults(DbConnectionOptions options)
    {
        if (options.ConnectionConfigs is [{ } single] && string.IsNullOrWhiteSpace(single.ConfigId))
        {
            single.ConfigId = DbConnectionOptions.Main;
        }
    }

    public ValidateOptionsResult Validate(string? name, DbConnectionOptions options)
    {
        if (name is not null && name != Options.DefaultName)
        {
            return ValidateOptionsResult.Skip;
        }

        if (options.CommandTimeOut <= 0)
        {
            return ValidateOptionsResult.Fail($"{path}:CommandTimeOut 必须大于零。");
        }

        var connections = options.ConnectionConfigs;
        if (connections is not { Count: > 0 })
        {
            return ValidateOptionsResult.Fail($"{path}:ConnectionConfigs 至少需要一项。");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < connections.Count; i++)
        {
            var prefix = $"{path}:ConnectionConfigs:{i}";
            var item = connections[i];
            if (item?.DbSettings is null)
            {
                return ValidateOptionsResult.Fail($"{prefix} 或其 DbSettings 不能为空。");
            }

            var aop = item.AopSettings;
            if (aop is null || aop.SlowSqlTime <= 0)
            {
                return ValidateOptionsResult.Fail($"{prefix}:AopSettings 不能为空，SlowSqlTime 必须大于零。");
            }

            var fields = new HashSet<string>(StringComparer.Ordinal);
            if (aop.CreateTimeFields is null || aop.UpdateTimeFields is null ||
                aop.CreateTimeFields.Concat(aop.UpdateTimeFields).Any(field =>
                    string.IsNullOrWhiteSpace(field) || field.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
                    !fields.Add(field)))
            {
                return ValidateOptionsResult.Fail(
                    $"{prefix}:AopSettings 中的 CreateTimeFields、UpdateTimeFields 不能包含空白、重复或重叠的属性名。");
            }

            if (string.IsNullOrWhiteSpace(item.ConfigId) || item.ConfigId != item.ConfigId.Trim() ||
                item.ConfigId.Any(char.IsControl) || !names.Add(item.ConfigId))
            {
                return ValidateOptionsResult.Fail($"{prefix}:ConfigId 不能为空、带首尾空白或与其他项重名（包括仅大小写不同）。");
            }

            if (item.DbType is not { } type || !Enum.IsDefined(type))
            {
                return ValidateOptionsResult.Fail($"{prefix}:DbType 必须是有效的数据库类型。");
            }

            if (string.IsNullOrWhiteSpace(item.ConnectionString))
            {
                return ValidateOptionsResult.Fail($"{prefix}:ConnectionString 不能为空。");
            }

            if (type == DbType.Sqlite)
            {
                var normalized = NormalizeSqlite(item.ConnectionString);
                if (normalized is null)
                {
                    return ValidateOptionsResult.Fail(
                        $"{prefix}:ConnectionString 需要 SQLite 数据源，文件库仅支持 ReadOnly 或 ReadWrite。");
                }

                item.ConnectionString = normalized;
            }
        }

        return ValidateOptionsResult.Success;
    }

    private static string? NormalizeSqlite(string value)
    {
        // Microsoft.Data.Sqlite 的文件连接默认会创建文件。运行时只允许打开已有文件或显式内存库。
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = value };
            string? source = null;
            foreach (var key in new[] { "Data Source", "DataSource", "Filename" })
            {
                if (builder.TryGetValue(key, out var text))
                {
                    if (source is not null)
                    {
                        return null;
                    }

                    source = text.ToString();
                }
            }

            if (string.IsNullOrWhiteSpace(source) || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (builder.TryGetValue("Mode", out var mode))
            {
                if (mode.ToString()?.ToUpperInvariant() is not ("READWRITE" or "READONLY" or "MEMORY"))
                {
                    return null;
                }
            }
            else if (source != ":memory:")
            {
                builder["Mode"] = "ReadWrite";
            }

            return builder.ConnectionString;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
