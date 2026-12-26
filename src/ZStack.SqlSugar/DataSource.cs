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
            EntityMapping.UseUnderLine(external);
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

    public void Dispose()
    {
        _metadata.Dispose();
        _data.Dispose();
    }
}
