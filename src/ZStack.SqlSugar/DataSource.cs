using System.Reflection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SqlSugar;

namespace ZStack.SqlSugar;

// 按宿主和 ConfigId 共享定义与缓存。连接、事务、AOP 和可变映射列表均留在客户端上。
internal sealed class DataSource(SourceSettings settings, ILoggerFactory? loggerFactory) : IDisposable
{
    private readonly MemoryCache _metadata = new(new MemoryCacheOptions());
    private readonly MemoryCache _data = new(new MemoryCacheOptions());
    private readonly ILogger? _logger = loggerFactory?.CreateLogger("ZStack.SqlSugar.Command");

    public SqlSugarClient CreateClient()
    {
        var external = new ConfigureExternalServices
        {
            ReflectionInoCacheService = new SqlSugarCache(_metadata)
        };
        if (settings.Underline)
        {
            external.EntityNameService = MapTable;
            external.EntityService = MapColumn;
        }

        var client = new SqlSugarClient(new ConnectionConfig
        {
            ConfigId = settings.Id,
            DbType = settings.Type,
            ConnectionString = settings.ConnectionString,
            IsAutoCloseConnection = settings.AutoClose,
            InitKeyType = InitKeyType.Attribute,
            ConfigureExternalServices = external
        });
        try
        {
            client.Ado.CommandTimeOut = settings.Timeout;
            external.DataInfoCacheService = new SqlSugarCache(_data, client.Ado);
            new CommandDiagnostics(settings.Id, _logger).Attach(client);
            settings.Configure?.Invoke(client);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static void MapTable(Type type, EntityInfo table)
    {
        if (type.GetCustomAttribute<SugarTable>() is { } attribute && string.IsNullOrEmpty(attribute.TableName))
        {
            table.DbTableName = Underline(table.DbTableName);
        }
    }

    private static void MapColumn(PropertyInfo property, EntityColumnInfo column)
    {
        if (!column.IsIgnore && property.GetCustomAttribute<SugarColumn>() is { } attribute &&
            string.IsNullOrEmpty(attribute.ColumnName))
        {
            column.DbColumnName = Underline(column.DbColumnName);
        }
    }

    private static string Underline(string name) =>
        name.All(char.IsUpper) ? name.ToLowerInvariant() : UtilMethods.ToUnderLine(name);

    public void Dispose()
    {
        _metadata.Dispose();
        _data.Dispose();
    }
}
