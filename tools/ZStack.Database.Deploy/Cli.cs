using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy;

internal sealed record Request(string Command, string Config, string? Manifest, string Source, long? Target,
    bool Create, int Timeout, string? Assembly, string? ConnectionEnv, bool AllowNonAtomic)
{
    public static Request Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("status" or "plan" or "apply"))
        {
            throw new InputError("请选择 status、plan 或 apply。");
        }

        var flags = new HashSet<string>(StringComparer.Ordinal);
        string? config = null, manifest = null, assembly = null, env = null;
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

            if (option is "--create" or "--json" or "--allow-non-transactional")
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
                case "--assembly": assembly = value; break;
                case "--connection-env": env = value; break;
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

        if (config is null || (args[0] != "apply" && flags.Overlaps(["--create", "--allow-non-transactional"])))
        {
            throw new InputError("需要 --config。只有 apply 可指定 --create 或 --allow-non-transactional。");
        }

        return new Request(args[0], config, manifest, source, target, flags.Contains("--create"), timeout, assembly, env,
            flags.Contains("--allow-non-transactional"));
    }
}

internal sealed class InputError(string message) : Exception(message);
internal sealed class HistoryError(string message) : Exception(message);
internal sealed class LockError() : Exception("等待数据库部署锁超时。请检查其他部署或写入任务。");
internal sealed class ScriptError(string message) : Exception(message);

internal static class Cli
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Usage = """
        zstack-db status|plan|apply --config FILE [--manifest FILE] [--source ID] [--to VERSION]
                                    [--assembly FILE] [--connection-env NAME] [--timeout SECONDS]
                                    [--create] [--allow-non-transactional] [--json]

        status   核对迁移历史，列出已执行和待执行的版本。
        plan     SQLite 在内存副本试跑。服务端数据库只读核对历史，列出待执行项。
        apply    部署单个数据源。--create 只允许新建 SQLite 文件。

        --config     含 DbConnection 的 JSON 文件。
        --manifest   含 DatabaseDeployment 的 JSON 文件，默认与 --config 相同。
        --source     区分大小写的 ConfigId，默认为 Main。
        --assembly   加载可信实体 DLL。CodeFirst 建新表，AddColumns 加可空列，Seed 按主键播种。
        --connection-env  从指定环境变量读取所选数据源的完整连接串。
        --allow-non-transactional  MySQL、Oracle 部署须确认 DDL 可能已提交。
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
        var nonAtomic = false;
        try
        {
            var request = Request.Parse(args);
            var deployment = Deployment.Load(request);
            nonAtomic = request.Command == "apply" && !deployment.Adapter.Atomic;
            var report = deployment.Adapter.Run(deployment, request, token);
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
                System.Data.Common.DbException => (5, "连接数据库或执行命令失败，请核对服务端配置与权限。"),
                IOException or UnauthorizedAccessException => (5, "文件操作失败，请检查文件、目录及访问权限。"),
                _ => (5, "部署失败，请检查配置和数据库状态。")
            };
            if (nonAtomic && code is 5 or 130)
            {
                message += "本次操作可能已部分提交。请核对迁移历史和实际结构，勿直接重试。";
            }
            error.WriteLine(json ? JsonSerializer.Serialize(new { code, message }, Json) : message);
            return code;
        }
    }
}
