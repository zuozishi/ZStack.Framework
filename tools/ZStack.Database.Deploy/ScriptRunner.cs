using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace ZStack.Database.Deploy;

internal static class ScriptRunner
{
    public static long Run(SqliteTransaction tx, Migration migration, CancellationToken token)
    {
        var db = tx.Connection!;
        var handle = db.Handle!;
        var before = raw.sqlite3_total_changes(handle);
        if (raw.sqlite3_set_authorizer(handle, (strdelegate_authorizer)Authorize, null) != raw.SQLITE_OK)
        {
            throw new ScriptError("无法设置 SQLite 脚本执行限制。");
        }

        try
        {
            raw.sqlite3_progress_handler(handle, 1000, _ => token.IsCancellationRequested ? 1 : 0, null);
            foreach (var sql in migration.Statements())
            {
                token.ThrowIfCancellationRequested();
                using var command = db.CreateCommand();
                command.Transaction = tx;
                command.CommandText = sql;
                // ExecuteNonQuery 可能在关闭首个结果集时忽略后续语句的异常。
                // 必须把每个结果读完，确保最后一句也执行成功后才登记版本。
                using var reader = command.ExecuteReader();
                do
                {
                    while (reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                    }
                } while (reader.NextResult());
            }

            return (long)raw.sqlite3_total_changes(handle) - before;
        }
        catch (SqliteException e) when (e.SqliteErrorCode is not (raw.SQLITE_BUSY or raw.SQLITE_LOCKED))
        {
            token.ThrowIfCancellationRequested();
            var detail = e.SqliteErrorCode switch
            {
                raw.SQLITE_AUTH => "脚本试图更改事务、数据库边界或迁移历史。",
                raw.SQLITE_CONSTRAINT => "数据违反约束。",
                raw.SQLITE_ERROR => "请检查 SQL 语法和表、列名称。",
                _ => "请检查数据库及脚本。"
            };
            throw new ScriptError($"版本 {migration.Version} 执行失败，SQLite 错误码 {e.SqliteExtendedErrorCode}。{detail}");
        }
        finally
        {
            raw.sqlite3_progress_handler(handle, 0, null, null);
            raw.sqlite3_set_authorizer(handle, (strdelegate_authorizer?)null, null);
        }
    }

    // 由 SQLite 解析语句。触发器体、字符串和注释中的分号不会被误当成脚本分隔符。
    private static int Authorize(object unused, int action, string first, string second, string schema, string trigger)
    {
        if (string.Equals(first, MigrationHistory.Table, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(second, MigrationHistory.Table, StringComparison.OrdinalIgnoreCase) ||
            (schema == "temp" && !(first == "sqlite_temp_master" && action is raw.SQLITE_READ or raw.SQLITE_UPDATE)))
        {
            return raw.SQLITE_DENY;
        }

        return action switch
        {
            // ALTER TABLE 重写 sqlite_temp_master，添加 CHECK 约束时还会调用只读的 quick_check。
            raw.SQLITE_PRAGMA when first == "quick_check" => raw.SQLITE_OK,
            raw.SQLITE_TRANSACTION or raw.SQLITE_SAVEPOINT or raw.SQLITE_ATTACH or raw.SQLITE_DETACH or
                raw.SQLITE_PRAGMA or raw.SQLITE_CREATE_VTABLE or raw.SQLITE_DROP_VTABLE => raw.SQLITE_DENY,
            raw.SQLITE_FUNCTION when string.Equals(second, "load_extension", StringComparison.OrdinalIgnoreCase)
                => raw.SQLITE_DENY,
            _ => raw.SQLITE_OK
        };
    }
}
