using System.Reflection;
using SqlSugar;

namespace ZStack.SqlSugar;

// 运行客户端和部署工具共享相同的下划线映射约定。
internal static class EntityMapping
{
    // 金仓驱动默认转成大写。保留显式映射，使运行时和部署 SQL 使用相同的标识符。
    public static ConnMoreSettings? MoreSettings(DbType type) =>
        type == DbType.Kdbndp ? new ConnMoreSettings { IsAutoToUpper = false } : null;

    public static void UseUnderLine(ConfigureExternalServices external)
    {
        external.EntityNameService = MapTable;
        external.EntityService = MapColumn;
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
}
