using System.Data.Common;
using System.Globalization;
using SqlSugar;
using ParameterKind = System.Data.DbType;

namespace ZStack.Database.Deploy;

// 标识符在 ModelCatalog 中校验。所有类型均从封闭映射生成，不拼接来自属性的 SQL。
internal sealed class ModelSql(DbConnection db, DbTransaction? tx, DbType provider, CancellationToken token)
{
    public static ParameterKind ParameterType(EntityColumnInfo column)
    {
        var type = Nullable.GetUnderlyingType(column.PropertyInfo.PropertyType) ?? column.PropertyInfo.PropertyType;
        if (type == typeof(Guid))
        {
            return ParameterKind.Guid;
        }
        if (!type.IsEnum)
        {
            return Type.GetTypeCode(type) switch
            {
                TypeCode.String => ParameterKind.String,
                TypeCode.Int16 => ParameterKind.Int16,
                TypeCode.Int32 => ParameterKind.Int32,
                TypeCode.Int64 => ParameterKind.Int64,
                TypeCode.Decimal => ParameterKind.Decimal,
                TypeCode.Boolean => ParameterKind.Boolean,
                TypeCode.DateTime => ParameterKind.DateTime,
                _ => throw new InputError("种子与新增列只支持普通标量。其他映射请使用 SQL 版本。")
            };
        }
        throw new InputError("枚举映射请使用 SQL 版本。");
    }

    public static string AdditionType(DbType type, EntityColumnInfo column, long version)
    {
        if (!column.IsNullable || column.IsIdentity || column.IsPrimarykey ||
            !string.IsNullOrEmpty(column.OldDbColumnName) || !string.IsNullOrEmpty(column.DataType) ||
            !string.IsNullOrEmpty(column.DefaultValue) || !string.IsNullOrEmpty(column.OracleSequenceName) ||
            column.IndexGroupNameList?.Any() == true || column.UIndexGroupNameList?.Any() == true ||
            column.IsJson || column.IsArray || column.IsTranscoding || !string.IsNullOrEmpty(column.ColumnDescription) ||
            column.SqlParameterDbType is not null || !string.IsNullOrEmpty(column.QuerySql) || column.IsOwnsOne ||
            column.IsDisabledAlterColumn || column.IsEnableUpdateVersionValidation)
        {
            throw new InputError($"版本 {version} 仅允许新增无约束、无默认值、无备注的普通可空列。");
        }

        var kind = ParameterType(column);
        var oracle = type == DbType.Oracle;
        return kind switch
        {
            ParameterKind.String when column.Length is >= 1 and <= 2000 =>
                (type switch { DbType.SqlServer => "nvarchar", DbType.Oracle => "nvarchar2", _ => "varchar" })
                + $"({column.Length})",
            ParameterKind.Int16 => oracle ? "number(5)" : "smallint",
            ParameterKind.Int32 => oracle ? "number(10)" : "integer",
            ParameterKind.Int64 => oracle ? "number(19)" : "bigint",
            ParameterKind.Decimal when column.Length is >= 1 and <= 28 &&
                column.DecimalDigits >= 0 && column.DecimalDigits <= column.Length =>
                $"decimal({column.Length},{column.DecimalDigits})",
            ParameterKind.Boolean => type switch
            {
                DbType.Oracle => "number(1)",
                DbType.SqlServer => "bit",
                _ => "boolean"
            },
            ParameterKind.DateTime => type switch
            {
                DbType.Kdbndp => KingbaseAdapter.Timestamp,
                DbType.Oracle or DbType.PostgreSQL => "timestamp",
                DbType.SqlServer => "datetime2",
                _ => "datetime"
            },
            ParameterKind.Guid when type == DbType.SqlServer => "uniqueidentifier",
            ParameterKind.Guid when type is DbType.PostgreSQL or DbType.Kdbndp => "uuid",
            ParameterKind.Guid when type == DbType.Sqlite => "text",
            _ => throw new InputError($"版本 {version} 的新增列类型、长度或精度不受支持，请使用 SQL 版本。")
        };
    }

    public void CheckTable(SqlSugarClient client, EntityModel model, long version, bool adding)
    {
        var expected = adding ? model.Columns.Except(model.Added).ToArray() : model.Columns;
        var actual = provider == DbType.Oracle
            ? OracleAdapter.ReadColumns(db, tx, model.Table)
            : client.DbMaintenance.GetColumnInfosByTableName(model.Table, false);
        if (actual.Count != expected.Length || expected.Any(column => !actual.Any(c =>
            string.Equals(c.DbColumnName, column.DbColumnName, StringComparison.OrdinalIgnoreCase) &&
            c.IsPrimarykey == column.IsPrimarykey && (c.IsPrimarykey || c.IsNullable == column.IsNullable) &&
            Compatible(model.Provider, column, c))))
        {
            throw new HistoryError($"版本 {version} 的现有表结构与实体基线不一致。请核对真实列、主键和类型。");
        }
    }

    private static bool Compatible(DbType provider, EntityColumnInfo column, DbColumnInfo actual)
    {
        var type = actual.DataType.Split('(')[0].Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(column.DataType))
        {
            return string.Equals(type, column.DataType.Split('(')[0].Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return ParameterType(column) switch
        {
            ParameterKind.String => type is "text" or "ntext" or "clob" or "nclob" ||
                (type is "varchar" or "varchar2" or "nvarchar" or "nvarchar2" or "character varying" or "char" or "nchar" &&
                 (column.Length == 0 || actual.Length <= 0 || column.Length == actual.Length ||
                  (provider == DbType.SqlServer && type == "nvarchar" && column.Length * 2 == actual.Length))),
            ParameterKind.Int16 => type is "smallint" or "int2" or "integer" or "number",
            ParameterKind.Int32 => type is "int" or "integer" or "int4" or "number" or "serial",
            ParameterKind.Int64 => type is "bigint" or "int8" or "number" or "bigserial" ||
                (provider == DbType.Sqlite && type == "integer"),
            ParameterKind.Boolean => type is "bit" or "boolean" or "bool" or "tinyint" or "number" or "integer",
            ParameterKind.Decimal => type is "decimal" or "numeric" or "number",
            ParameterKind.DateTime => type is "datetime" or "datetime2" or "date" or "timestamp"
                or "timestamp without time zone" or "timestamp with time zone",
            ParameterKind.Guid => type is "guid" or "uuid" or "uniqueidentifier" or "char" or "varchar" or "text" or "raw",
            _ => false
        };
    }

    private string Quote(string name) => provider switch
    {
        DbType.MySql => $"`{name}`",
        DbType.SqlServer => $"[{name}]",
        DbType.PostgreSQL => $"\"{name.ToLowerInvariant()}\"",
        DbType.Oracle => $"\"{name.ToUpperInvariant()}\"",
        _ => $"\"{name}\""
    };

    public void AddColumns(EntityModel model, long version)
    {
        foreach (var column in model.Added)
        {
            token.ThrowIfCancellationRequested();
            var definition = $"{Quote(column.DbColumnName)} {AdditionType(provider, column, version)} NULL";
            using var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"ALTER TABLE {Quote(model.Table)} ADD {definition}";
            command.ExecuteNonQuery();
        }
    }

    public long ApplySeed(SeedPlan seed)
    {
        var table = Quote(seed.Model.Table);
        var columns = seed.Model.Columns;
        var names = columns.Select(c => Quote(c.DbColumnName)).ToArray();
        var prefix = provider == DbType.Oracle ? ":" : "@";
        string Placeholder(int i) => $"{prefix}p{i}";
        var filter = string.Join(" AND ", seed.Keys.Select(i => $"{names[i]} = {Placeholder(i)}"));
        var hasUpdates = seed.Updates.Length > 0;
        var projection = hasUpdates ? string.Join(", ", seed.Updates.Select(i => names[i])) : "1";
        var assignments = string.Join(", ", seed.Updates.Select(i => $"{names[i]} = {Placeholder(i)}"));
        var all = Enumerable.Range(0, columns.Length).ToArray();
        var changed = 0L;
        foreach (var row in seed.Rows)
        {
            token.ThrowIfCancellationRequested();
            bool exists;
            using (var check = CreateCommand($"SELECT {projection} FROM {table} WHERE {filter}", seed.Keys, row))
            using (var reader = check.ExecuteReader())
            {
                exists = reader.Read();
                if (exists && (!hasUpdates || seed.Updates.Select((i, pos) => Equal(reader, pos, row[i])).All(equal => equal)))
                {
                    continue;
                }
            }

            using var write = exists
                ? CreateCommand($"UPDATE {table} SET {assignments} WHERE {filter}", seed.Updates.Concat(seed.Keys), row)
                : CreateCommand($"INSERT INTO {table} ({string.Join(", ", names)}) VALUES ({string.Join(", ", all.Select(Placeholder))})", all, row);
            if (write.ExecuteNonQuery() != 1)
            {
                throw new ScriptError("种子写入行数异常，请核对主键和并发写入。");
            }
            changed++;
        }

        return changed;

        DbCommand CreateCommand(string sql, IEnumerable<int> indices, object?[] values)
        {
            var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = sql;
            // 参数顺序与 SQL 中的引用顺序一致，同时兼容 Oracle 默认位置绑定。
            foreach (var i in indices)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = $"p{i}";
                parameter.DbType = ParameterType(columns[i]);
                parameter.Value = values[i] ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            return command;
        }
    }

    private static bool Equal(DbDataReader reader, int ordinal, object? expected)
    {
        if (reader.IsDBNull(ordinal) || expected is null)
        {
            return expected is null && reader.IsDBNull(ordinal);
        }

        var actual = reader.GetValue(ordinal);
        return expected is Guid guid
            ? reader.GetGuid(ordinal) == guid
            : Equals(expected, Convert.ChangeType(actual, expected.GetType(), CultureInfo.InvariantCulture));
    }
}
