using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>从当前作用域获取的长整型主键生成器。按需调用，必须返回正数。</summary>
/// <param name="source">当前客户端的 ConfigId。</param>
public delegate long SqlSugarLongIdGenerator(string source);

/// <summary>应用自定义的对象写入回调。仅处理未由内置策略管理的可写普通字段。</summary>
/// <param name="source">当前客户端的 ConfigId。</param>
/// <param name="value">SqlSugar 提供的原始属性值。</param>
/// <param name="field">字段和写入类型。调用 SetValue 设置新值。</param>
public delegate void SqlSugarEntityAudit(string source, object? value, DataFilterModel field);

internal sealed class EntityWrites(SourceSettings settings, IServiceProvider scope, TimeProvider clock,
    SqlSugarEntityAudit[] audits)
{
    private SqlSugarLongIdGenerator? _nextId;

    public static void Attach(SqlSugarClient client, SourceSettings settings, IServiceProvider scope, TimeProvider clock)
    {
        var audits = scope.GetServices<SqlSugarEntityAudit>().ToArray();
        if (settings.AutoFillId || settings.Created.Count > 0 || settings.Updated.Count > 0 || audits.Length > 0)
        {
            client.Aop.DataExecuting = new EntityWrites(settings, scope, clock, audits).Write;
        }
    }

    private void Write(object? value, DataFilterModel field)
    {
        var column = field.EntityColumnInfo;
        if (column?.PropertyInfo is not { CanWrite: true } property || column.IsIgnore || column.IsIdentity ||
            !string.IsNullOrEmpty(column.OracleSequenceName))
        {
            return;
        }

        var writable = field.OperationType switch
        {
            DataFilterType.InsertByObject =>
                !column.IsOnlyIgnoreInsert && !column.InsertServerTime && string.IsNullOrEmpty(column.InsertSql),
            DataFilterType.UpdateByObject =>
                !column.IsOnlyIgnoreUpdate && !column.UpdateServerTime && string.IsNullOrEmpty(column.UpdateSql),
            _ => false
        };
        if (!writable)
        {
            return;
        }

        var insert = field.OperationType == DataFilterType.InsertByObject;
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (column.IsPrimarykey)
        {
            if (insert && settings.AutoFillId)
            {
                SetKey(field, type, value);
            }

            return;
        }

        if (settings.Created.Contains(property.Name))
        {
            if (insert)
            {
                SetTime(field, type, value);
            }

            return;
        }

        if (settings.Updated.Contains(property.Name))
        {
            SetTime(field, type, insert ? value : null);
            return;
        }

        foreach (var audit in audits)
        {
            audit(settings.Id, value, field);
        }
    }

    private void SetTime(DataFilterModel field, Type type, object? supplied)
    {
        if (type == typeof(DateTime))
        {
            if (supplied is null || supplied is DateTime date && date == default)
            {
                field.SetValue(clock.GetUtcNow().UtcDateTime);
            }
        }
        else if (type == typeof(DateTimeOffset))
        {
            if (supplied is null || supplied is DateTimeOffset date && date == default)
            {
                field.SetValue(clock.GetUtcNow());
            }
        }
        else
        {
            throw new InvalidOperationException("自动时间字段必须是 DateTime、DateTimeOffset 或对应的可空类型。");
        }
    }

    private void SetKey(DataFilterModel field, Type type, object? value)
    {
        if (type == typeof(long) && value is null or 0L)
        {
            _nextId ??= scope.GetService<SqlSugarLongIdGenerator>() ??
                throw new InvalidOperationException("自动填充 long 主键需要注册 SqlSugarLongIdGenerator。");
            var id = _nextId(settings.Id);
            if (id <= 0)
            {
                throw new InvalidOperationException("SqlSugarLongIdGenerator 必须返回正数。");
            }

            field.SetValue(id);
        }
        else if (type == typeof(Guid) && (value is null || value is Guid id && id == Guid.Empty))
        {
            field.SetValue(Guid.NewGuid());
        }
        else if (type == typeof(string) && value is null or "")
        {
            field.SetValue(Guid.NewGuid().ToString("N"));
        }
    }
}
