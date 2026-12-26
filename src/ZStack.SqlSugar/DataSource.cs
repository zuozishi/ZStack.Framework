using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SqlSugar;

namespace ZStack.SqlSugar;

// 按宿主和 ConfigId 共享定义与缓存。连接、事务、AOP 和可变映射列表均留在客户端上。
internal sealed class DataSource(SourceSettings settings, ILoggerFactory? loggerFactory) : IDisposable
{
    private readonly MemoryCache _metadata = new(new MemoryCacheOptions());
    private readonly MemoryCache _data = new(new MemoryCacheOptions());
    private readonly ILogger? _logger = loggerFactory?.CreateLogger("ZStack.SqlSugar.Command");

    public SqlSugarClient CreateClient(IServiceProvider scope)
    {
        var external = new ConfigureExternalServices
        {
            ReflectionInoCacheService = new SqlSugarCache(_metadata)
        };
        if (settings.Underline)
        {
            EntityMapping.UseUnderLine(external);
        }

        if (settings.Created.Count != 0)
        {
            // 阻止脱离跟踪的对象把默认值写回创建时间列，保留应用选择的下划线映射。
            external.EntityService += (property, column) =>
            {
                if (!column.IsPrimarykey && !column.IsIgnore && settings.Created.Contains(property.Name))
                {
                    column.IsOnlyIgnoreUpdate = true;
                }
            };
        }

        var client = new SqlSugarClient(new ConnectionConfig
        {
            ConfigId = settings.Id,
            DbType = settings.Type,
            ConnectionString = settings.ConnectionString,
            IsAutoCloseConnection = settings.AutoClose,
            MoreSettings = EntityMapping.MoreSettings(settings.Type),
            InitKeyType = InitKeyType.Attribute,
            ConfigureExternalServices = external
        });
        try
        {
            client.Ado.CommandTimeOut = settings.Timeout;
            external.DataInfoCacheService = new SqlSugarCache(_data, client.Ado);
            var clock = scope.GetService<TimeProvider>() ?? TimeProvider.System;
            new CommandDiagnostics(settings.Id, _logger, clock, settings.SlowThresholdMs).Attach(client);
            EntityWrites.Attach(client, settings, scope, clock);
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
