using System.Diagnostics.CodeAnalysis;
using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>按配置名选择当前作用域的客户端。并行数据库操作应分别使用独立作用域。</summary>
public interface ISqlSugarService
{
    /// <summary>只查数据源定义，不创建客户端。</summary>
    bool Contains(string? configId = null);

    /// <summary>省略名称时解析 Main，未配置时抛出 KeyNotFoundException。</summary>
    ISqlSugarClient Get(string? configId = null);

    /// <summary>未配置时返回 false。已配置的数据源若初始化失败则保留异常。</summary>
    bool TryGet(string? configId, [NotNullWhen(true)] out ISqlSugarClient? client);
}

internal sealed class SqlSugarService(DatabaseCatalog catalog, Func<string, ISqlSugarClient> resolve)
    : ISqlSugarService
{
    public bool Contains(string? configId = null) => catalog.Contains(configId ?? DbConnectionOptions.Main);

    public ISqlSugarClient Get(string? configId = null) =>
        TryGet(configId, out var client) ? client : throw DatabaseCatalog.Missing();

    public bool TryGet(string? configId, [NotNullWhen(true)] out ISqlSugarClient? client)
    {
        var id = configId ?? DbConnectionOptions.Main;
        client = catalog.Contains(id) ? resolve(id) : null;
        return client is not null;
    }
}
