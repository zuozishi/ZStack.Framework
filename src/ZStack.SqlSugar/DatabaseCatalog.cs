using Microsoft.Extensions.Options;
using SqlSugar;

namespace ZStack.SqlSugar;

internal sealed class DatabaseCatalog(IOptions<DbConnectionOptions> options)
{
    private readonly Dictionary<string, SourceSettings> _sources = options.Value.ConnectionConfigs.ToDictionary(
        item => item.ConfigId!, item => new SourceSettings(item, options.Value), StringComparer.Ordinal);

    public bool Contains(string id) => _sources.ContainsKey(id);

    public SourceSettings Get(string id) => _sources.TryGetValue(id, out var settings) ? settings : throw Missing();

    public static KeyNotFoundException Missing() => new("未配置指定的 SqlSugar 数据源。默认客户端需要名为 Main 的数据源。");
}

// 从已经校验的选项复制不可变定义，避免把可修改的 ConnectionConfig 交给多个客户端。
internal sealed class SourceSettings(DbConnectionConfig connection, DbConnectionOptions options)
{
    public string Id { get; } = connection.ConfigId!;
    public DbType Type { get; } = connection.DbType!.Value;
    public string ConnectionString { get; } = connection.ConnectionString!;
    public bool AutoClose { get; } = connection.IsAutoCloseConnection;
    public bool Underline { get; } = connection.DbSettings.EnableUnderLine;
    public int Timeout { get; } = options.CommandTimeOut;
    public Action<SqlSugarClient>? Configure { get; } = options.ConfigureClient;
}
