using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>单个客户端上的本地事务。</summary>
public static class TransactionExtensions
{
    /// <summary>操作成功才提交。失败或提交前收到取消信号时回滚，不支持嵌套事务。</summary>
    public static async Task ExecuteInTransactionAsync(this ISqlSugarClient client,
        Func<ISqlSugarClient, CancellationToken, Task> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var ado = client.Ado;
        if (ado.Transaction is not null)
        {
            throw new InvalidOperationException("当前客户端已有事务。请复用外层事务。");
        }

        var previous = ado.CancellationToken;
        await ado.BeginTranAsync();
        try
        {
            await operation(client, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await ado.CommitTranAsync();
        }
        catch (Exception failure)
        {
            if (ado.Transaction is not null)
            {
                try
                {
                    ado.CancellationToken = null;
                    await ado.RollbackTranAsync();
                }
                catch (Exception rollback)
                {
                    throw new AggregateException("事务执行和回滚均失败。", failure, rollback);
                }
            }

            throw;
        }
        finally
        {
            ado.CancellationToken = previous;
        }
    }
}
