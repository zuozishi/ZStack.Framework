using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using SqlSugar;

namespace ZStack.Database.Deploy;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class SeedDefinition
{
    public required string Source { get; init; }
    public string Mode { get; init; } = "InsertOnly";
    public string[] UpdateColumns { get; init; } = [];
}

// 校验时只物化一次。执行只使用已参与校验的标量值，不再调用用户代码。
internal sealed record SeedPlan(EntityModel Model, int[] Keys, int[] Updates, object?[][] Rows)
{
    public static SeedPlan Load(long version, Assembly assembly, IEnumerable<EntityModel> models, SeedDefinition seed)
    {
        var type = assembly.GetType(seed.Source);
        var property = type?.GetProperty("Rows", BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly);
        if (type is not { IsVisible: true, IsGenericType: false, IsClass: true } ||
            type.Assembly != assembly || type.FullName != seed.Source ||
            property?.GetMethod is not { IsPublic: true } || !property.PropertyType.IsGenericType ||
            property.PropertyType.GetGenericTypeDefinition() != typeof(IReadOnlyList<>))
        {
            throw new InputError($"版本 {version} 的种子类需公开声明静态只读列表属性 IReadOnlyList<T> Rows。");
        }

        var entity = property.PropertyType.GenericTypeArguments[0];
        var model = models.SingleOrDefault(m => m.Type == entity)
            ?? throw new InputError($"版本 {version} 的种子必须使用该表最近一次声明的实体类型。");
        var columns = model.Columns;
        var keys = Enumerable.Range(0, columns.Length).Where(i => columns[i].IsPrimarykey).ToArray();
        if (keys.Length == 0 || columns.Any(c => c.IsIdentity || !string.IsNullOrEmpty(c.OracleSequenceName) ||
            c.IsOnlyIgnoreInsert || c.InsertServerTime || !string.IsNullOrEmpty(c.InsertSql) ||
            c.IsJson || c.IsArray || c.IsTranscoding || !string.IsNullOrEmpty(c.DataType) ||
            c.SqlParameterDbType is not null || !string.IsNullOrEmpty(c.QuerySql) || c.IsOwnsOne ||
            c.PropertyInfo.GetMethod is not { IsPublic: true } || c.PropertyInfo.GetIndexParameters().Length > 0))
        {
            throw new InputError($"版本 {version} 的种子需要显式主键和可直接读写的普通映射列。");
        }
        foreach (var c in columns)
        {
            ModelSql.ParameterType(c);
        }

        var updates = seed.UpdateColumns.Select(name => Array.FindIndex(columns, c => c.DbColumnName == name)).ToArray();
        if (seed.Mode is not ("InsertOnly" or "Upsert") || (seed.Mode == "Upsert") != (updates.Length > 0) ||
            updates.Distinct().Count() != updates.Length ||
            updates.Any(i => i < 0 || columns[i].IsPrimarykey || columns[i].IsOnlyIgnoreUpdate ||
                columns[i].IsEnableUpdateVersionValidation || columns[i].UpdateServerTime || !string.IsNullOrEmpty(columns[i].UpdateSql)))
        {
            throw new InputError($"版本 {version} 的 InsertOnly 禁止更新。Upsert 需显式列出不重复、可更新的非主键列名。");
        }

        var uniqueKeys = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<object?[]>();
        if (property.GetValue(null) is not IEnumerable items)
        {
            throw new InputError($"版本 {version} 的种子 Rows 为空。");
        }

        foreach (var item in items)
        {
            if (item?.GetType() != entity)
            {
                throw new InputError($"版本 {version} 存在空种子行或实体类型不一致。");
            }
            var values = columns.Select(c => c.PropertyInfo.GetValue(item)).ToArray();
            for (var i = 0; i < columns.Length; i++)
            {
                var column = columns[i];
                var value = values[i];
                if (value is null && (!column.IsNullable || column.IsPrimarykey) ||
                    value is string s && ((column.Length > 0 && s.Length > column.Length) ||
                        (column.IsPrimarykey && string.IsNullOrWhiteSpace(s)) || (model.Provider == DbType.Oracle && s.Length == 0)))
                {
                    throw new InputError($"版本 {version} 的种子含空主键、必填字段缺失或文本过长。");
                }
            }
            if (!uniqueKeys.Add(JsonSerializer.Serialize(keys.Select(i => KeyPart(values[i])))))
            {
                throw new InputError($"版本 {version} 的种子包含重复主键。");
            }
            rows.Add(values);
        }

        if (rows.Count == 0)
        {
            throw new InputError($"版本 {version} 的种子必须至少包含一行。");
        }
        return new SeedPlan(model, keys, updates, rows.ToArray());
    }

    // 相同的 decimal 数值可能带不同小数位数。字符串在序列化转义前统一大小写。
    private static object? KeyPart(object? value) => value switch
    {
        decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
        string text => text.ToUpperInvariant(),
        DateTime time => time.Ticks,
        _ => value
    };
}
