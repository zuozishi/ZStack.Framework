using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy;

internal sealed record Request(string Command, string Config, string? Manifest, string Source, long? Target,
    bool Create, int Timeout)
{
    public static Request Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("status" or "plan" or "apply"))
        {
            throw new InputError("请选择 status、plan 或 apply。");
        }

        var flags = new HashSet<string>(StringComparer.Ordinal);
        string? config = null, manifest = null;
        var source = "Main";
        long? target = null;
        var timeout = 5;
        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i];
            if (!flags.Add(option))
            {
                throw new InputError("参数不能重复。");
            }

            if (option is "--create" or "--json")
            {
                continue;
            }

            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
            {
                throw new InputError("缺少参数值，请使用 --help 查看用法。");
            }

            var value = args[i];
            switch (option)
            {
                case "--config": config = value; break;
                case "--manifest": manifest = value; break;
                case "--source": source = value; break;
                case "--to" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                                 && version > 0:
                    target = version;
                    break;
                case "--timeout" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                                      && seconds is >= 1 and <= 3600:
                    timeout = seconds;
                    break;
                default: throw new InputError("参数或数值无效，请使用 --help 查看用法。");
            }
        }

        if (config is null || (flags.Contains("--create") && args[0] != "apply"))
        {
            throw new InputError("需要 --config。只有 apply 可指定 --create。");
        }

        return new Request(args[0], config, manifest, source, target, flags.Contains("--create"), timeout);
    }
}

internal sealed class InputError(string message) : Exception(message);
internal sealed class HistoryError(string message) : Exception(message);
internal sealed class LockError() : Exception("等待 SQLite 写锁超时。请检查其他部署或写入任务。");
internal sealed class ScriptError(string message) : Exception(message);

internal static class Cli
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Usage = """
        zstack-db status|plan|apply --config FILE [--manifest FILE] [--source ID] [--to VERSION]
                                    [--create] [--timeout SECONDS] [--json]

        status   核对迁移历史，列出已执行和待执行的版本。
        plan     在内存副本试跑，目标文件不存在时从空库开始。
        apply    在一个事务中提交当前库的待执行版本。只有 --create 允许新建文件。

        --config     含 DbConnection 的 JSON 文件。
        --manifest   含 DatabaseDeployment 的 JSON 文件，默认与 --config 相同。
        --source     区分大小写的 ConfigId，默认为 Main。
        --to         运行至指定版本，默认最新版本。禁止降级。
        --timeout    写锁等待秒数，范围 1 到 3600，默认 5。
        --json       输出机器可读的 JSON。
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        if (args is ["--help" or "-h"])
        {
            output.WriteLine(Usage);
            return 0;
        }

        var json = args.Contains("--json");
        try
        {
            var request = Request.Parse(args);
            var deployment = Deployment.Load(request);
            var report = Migrator.Run(deployment, request, token);
            if (json)
            {
                output.WriteLine(JsonSerializer.Serialize(report, Json));
            }
            else
            {
                report.Print(output);
            }

            return 0;
        }
        catch (Exception ex)
        {
            // 供应商异常、JSON 解析错误和文件异常可能包含连接串、SQL、行数据或本地路径。
            var (code, message) = ex switch
            {
                OperationCanceledException => (130, "已取消部署。"),
                InputError => (2, ex.Message),
                JsonException => (2, "配置或清单 JSON 无效，请核对字段名、数据类型和重复键。"),
                HistoryError => (3, ex.Message),
                LockError or SqliteException { SqliteErrorCode: 5 or 6 } => (4, new LockError().Message),
                ScriptError => (5, ex.Message),
                SqliteException e => (5, $"数据库操作失败，SQLite 错误码 {e.SqliteErrorCode}。"),
                IOException or UnauthorizedAccessException => (5, "文件操作失败，请检查文件、目录及访问权限。"),
                _ => (5, "部署失败，请检查配置和数据库状态。")
            };
            error.WriteLine(json ? JsonSerializer.Serialize(new { code, message }, Json) : message);
            return code;
        }
    }
}
