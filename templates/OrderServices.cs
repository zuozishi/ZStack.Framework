using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
#if (EnableSnowflake)
using ZStack.Ids;
#if (EnableSqlSugar)
using ZStack.SqlSugar;
#endif
#endif

public static class OrderServices
{
    public static void AddOrderServices(this IServiceCollection services, IConfiguration configuration)
    {
#if (EnableSnowflake)
        if (!int.TryParse(configuration["Ids:WorkerId"], out var workerId) || workerId is < 0 or > 1023)
        {
            throw new OrderConfigurationException("请设置唯一的 Ids__WorkerId（0 到 1023）。");
        }
        services.AddZStackIds(workerId);
#if (EnableSqlSugar)
        services.AddScoped<SqlSugarLongIdGenerator>(sp =>
        {
            var generator = sp.GetRequiredService<IIdGenerator>();
            return _ => generator.NextId();
        });
#endif
#endif
#if (EnableSqlSugar)
        services.AddOrderDatabase(configuration);
#endif
    }
}

public sealed class OrderConfigurationException(string message) : InvalidOperationException(message);
