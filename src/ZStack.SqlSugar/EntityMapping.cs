using System.Reflection;
using SqlSugar;

namespace ZStack.SqlSugar;

// 运行客户端和部署工具共享相同的下划线映射约定。
internal static class EntityMapping
{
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
