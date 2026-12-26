using System.Data.Common;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal static class CodeFirstRunner
{
    public static long? Execute(DbConnection connection, DbTransaction? tx, Migration step, CancellationToken token,
        Action? beforeWrite = null)
    {
        var first = step.Models[0];
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var client = ModelCatalog.CreateClient(first.Provider, first.Underline, cache);
        if (first.Provider == DbType.Kdbndp)
        {
            KingbaseAdapter.ConfigureCodeFirst(client);
        }
        var ado = client.Ado;
        try
        {
            // 不另开连接。建表、后续 SQL 和迁移历史复用已持锁的会话和事务。
            client.CurrentConnectionConfig.ConnectionString = connection.ConnectionString;
            ado.Connection = connection;
            ado.Transaction = tx;
            client.Aop.OnLogExecuting = (sql, _) =>
            {
                token.ThrowIfCancellationRequested();
                // 非原子引擎上 SqlSugar 可自行开启短事务，但必须继续使用持锁连接。
                var sameTransaction = tx is null
                    ? ado.Transaction is null || ReferenceEquals(ado.Transaction.Connection, connection)
                    : ReferenceEquals(ado.Transaction, tx);
                if (!ReferenceEquals(ado.Connection, connection) || !sameTransaction)
                {
                    throw new ScriptError("CodeFirst 会话发生变化，已中止。");
                }
            };

            // 在写入非原子版本标记前完成整步结构检查，避免先改一张表再发现另一张冲突。
            var commands = new ModelSql(connection, tx, first.Provider, token);
            var adding = step.Script == "AddColumns";
            foreach (var model in step.Models)
            {
                token.ThrowIfCancellationRequested();
                var exists = client.DbMaintenance.IsAnyTable(model.Table, false);
                if (adding || step.Seed is not null)
                {
                    if (!exists)
                    {
                        throw new HistoryError($"版本 {step.Version} 缺少预期的目标表。");
                    }
                    commands.CheckTable(client, model, step.Version, adding);
                }
                else if (exists)
                {
                    throw new HistoryError($"版本 {step.Version} 的目标表已存在。请检查历史或使用显式增量版本。");
                }
            }

            beforeWrite?.Invoke();
            if (step.Seed is not null)
            {
                return commands.ApplySeed(step.Seed);
            }

            foreach (var model in step.Models)
            {
                token.ThrowIfCancellationRequested();
                if (adding)
                {
                    commands.AddColumns(model, step.Version);
                    commands.CheckTable(client, model, step.Version, false);
                    continue;
                }

                client.CodeFirst.InitTables(model.Type);
                if (!client.DbMaintenance.IsAnyTable(model.Table, false))
                {
                    throw new ScriptError($"版本 {step.Version} 未创建预期的实体表。");
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is not (HistoryError or ScriptError or OperationCanceledException))
        {
            token.ThrowIfCancellationRequested();
            throw new ScriptError($"版本 {step.Version} 的 {step.Script} 执行失败。请检查映射、数据与数据库权限。");
        }
        finally
        {
            // 连接的所有权归适配器，释放客户端时不能提前关闭会话或回滚事务。
            ado.Transaction = null;
            ado.Connection = null;
        }
    }
}
