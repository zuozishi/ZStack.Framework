using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy;

internal static class MigrationHistory
{
    internal const string Table = "__zstack_migrations";

    public static List<string> Check(SqliteTransaction tx, Deployment deployment)
    {
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT type FROM main.sqlite_schema WHERE name = $name COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$name", Table);
        var type = cmd.ExecuteScalar();
        if (type is null)
        {
            return [];
        }

        cmd.CommandText = """
            SELECT count(*) FROM pragma_table_info($name)
            WHERE (name = 'version' AND type = 'INTEGER' AND pk = 1)
               OR (name IN ('source', 'script', 'checksum', 'applied_utc') AND type = 'TEXT' AND [notnull] = 1)
            """;
        if (type as string != "table" || cmd.ExecuteScalar() is not 5L)
        {
            throw new HistoryError("迁移历史表名称已被占用或结构不兼容。");
        }

        cmd.Parameters.Clear();
        cmd.CommandText = $"SELECT version, source, script, checksum, applied_utc FROM main.{Table} ORDER BY version";
        using var reader = cmd.ExecuteReader();
        var history = new List<string>();
        while (reader.Read())
        {
            if (history.Count >= deployment.Migrations.Count)
            {
                throw new HistoryError("清单中缺少已部署版本，请恢复完整历史。");
            }

            var migration = deployment.Migrations[history.Count];
            if (reader.GetInt64(0) != migration.Version || reader.GetString(1) != deployment.Source ||
                reader.GetString(2) != migration.Script || reader.GetString(3) != migration.Checksum ||
                !DateTimeOffset.TryParseExact(reader.GetString(4), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _))
            {
                throw new HistoryError($"版本 {migration.Version} 与目标库历史不匹配。请核对数据源并恢复原清单和脚本。");
            }

            history.Add(reader.GetString(4));
        }

        return history;
    }

    public static void Create(SqliteTransaction tx)
    {
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            CREATE TABLE IF NOT EXISTS main.{Table} (
                version INTEGER PRIMARY KEY,
                source TEXT NOT NULL,
                script TEXT NOT NULL,
                checksum TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            )
            """;
        cmd.ExecuteNonQuery();
    }

    public static string Append(SqliteTransaction tx, string source, Migration migration)
    {
        var timestamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        // SQLite 在触发器被触发时才解析其主体，不能只依赖脚本执行期间的 authorizer。
        cmd.CommandText = """
            SELECT 1 FROM main.sqlite_schema
            WHERE type IN ('trigger', 'view') AND instr(lower(sql), $reserved) > 0 LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$reserved", Table);
        if (cmd.ExecuteScalar() is not null)
        {
            throw new HistoryError($"版本 {migration.Version} 存在使用迁移历史表保留名称的触发器或视图。");
        }

        cmd.Parameters.Clear();
        cmd.CommandText = $"""
            INSERT INTO main.{Table} (version, source, script, checksum, applied_utc)
            VALUES ($version, $source, $script, $checksum, $utc)
            """;
        cmd.Parameters.AddWithValue("$version", migration.Version);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$script", migration.Script);
        cmd.Parameters.AddWithValue("$checksum", migration.Checksum);
        cmd.Parameters.AddWithValue("$utc", timestamp);
        if (cmd.ExecuteNonQuery() != 1)
        {
            throw new HistoryError("写入迁移历史失败。");
        }

        return timestamp;
    }
}
