using System.Reflection;
using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>标记归属 Main 的系统表，优先于 Tenant。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SysTableAttribute : Attribute;

/// <summary>按 SysTable、Tenant 或默认库的顺序选择当前作用域的 SimpleClient。</summary>
public class DbRepository<TEntity>(ISqlSugarService service)
    : SimpleClient<TEntity>(service.Get(ResolveSource())) where TEntity : class, new()
{
    private static string? ResolveSource()
    {
        var type = typeof(TEntity);
        if (type.IsDefined(typeof(SysTableAttribute), false) ||
            type.GetCustomAttribute<TenantAttribute>(false) is not { } tenant)
        {
            return null;
        }

        var id = Convert.ToString(tenant.configId, System.Globalization.CultureInfo.InvariantCulture);
        return !string.IsNullOrWhiteSpace(id) ? id :
            throw new InvalidOperationException("实体的 Tenant 必须指定有效的 ConfigId。");
    }
}
