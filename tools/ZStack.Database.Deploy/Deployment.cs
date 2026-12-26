using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.Database.Deploy;

internal sealed record Deployment(string Source, IDatabaseAdapter Adapter, IReadOnlyList<Migration> Migrations)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static Deployment Load(Request request)
    {
        var configPath = Path.GetFullPath(request.Config);
        var manifestPath = request.Manifest is null ? configPath : Path.GetFullPath(request.Manifest);
        var config = Read(configPath);
        var adapter = SelectDatabase(config, request, Path.GetDirectoryName(configPath)!, out var underline);
        var manifest = manifestPath == configPath ? config : Read(manifestPath);
        var entries = manifest.DatabaseDeployment;
        if (entries is null || !entries.TryGetValue(request.Source, out var scripts) || scripts is not { Length: > 0 })
        {
            throw new InputError("DatabaseDeployment 中缺少指定数据源的迁移清单。");
        }

        var migrations = new List<Migration>();
        var directory = Path.GetDirectoryName(manifestPath)!;
        using var models = new ModelCatalog(request, adapter.Type, underline);
        long previous = 0;
        foreach (var entry in scripts)
        {
            if (entry is null || entry.Version <= previous)
            {
                throw new InputError("迁移 Version 必须是严格递增且不重复的正整数。");
            }

            var step = (entry.Script, entry.CodeFirst, entry.AddColumns, entry.Seed) switch
            {
                (not null, null, null, null) => Migration.Load(directory, entry.Version, entry.Script, entry.Shards),
                (null, { Length: > 0 }, null, null) when entry.Shards.Length == 0 =>
                    models.Load(entry.Version, entry.CodeFirst),
                (null, null, { Length: > 0 }, null) when entry.Shards.Length == 0 =>
                    models.Load(entry.Version, entry.AddColumns, adding: true),
                (null, null, null, not null) when entry.Shards.Length == 0 =>
                    models.Seed(entry.Version, entry.Seed),
                _ => throw new InputError($"版本 {entry.Version} 必须且只能指定 Script、CodeFirst、AddColumns 或 Seed。仅 SQL 支持 Shards。")
            };
            adapter.Validate(step);
            migrations.Add(step);
            previous = entry.Version;
        }

        if (request.Target is { } target && !migrations.Any(m => m.Version == target))
        {
            throw new InputError("--to 必须指定清单中存在的版本。");
        }

        return new Deployment(request.Source, adapter, migrations);
    }

    private static Document Read(string path)
    {
        if (!File.Exists(path))
        {
            throw new InputError("找不到配置文件或迁移清单。");
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<Document>(stream, Json) ?? throw new InputError("配置文件为空。");
    }

    private static IDatabaseAdapter SelectDatabase(Document config, Request request, string directory, out bool underline)
    {
        var sources = config.DbConnection?.ConnectionConfigs;
        if (sources is not { Length: > 0 })
        {
            throw new InputError("需要 DbConnection:ConnectionConfigs。");
        }

        Connection? selected = null;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (source is null)
            {
                throw new InputError("数据源不能为空。");
            }

            var id = source.ConfigId;
            if (sources.Length == 1 && string.IsNullOrWhiteSpace(id))
            {
                id = "Main";
            }

            if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || id.Any(char.IsControl) || !ids.Add(id))
            {
                throw new InputError("请检查 ConfigId。多库需显式命名，禁止重复或仅大小写不同的名称。");
            }

            if (id == request.Source)
            {
                selected = source;
            }
        }

        if (selected is null)
        {
            throw new InputError("找不到指定数据源。请核对 --source 和 ConfigId 的大小写。");
        }

        underline = selected.DbSettings?.EnableUnderLine ?? false;
        var value = request.ConnectionEnv is null
            ? selected.ConnectionString
            : Environment.GetEnvironmentVariable(request.ConnectionEnv);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InputError("所选数据源的连接串或指定的环境变量为空。");
        }

        return DatabaseAdapters.Select(selected.DbType, value, directory, request);
    }

    private sealed class Document
    {
        public Connections? DbConnection { get; init; }
        public Dictionary<string, Entry[]>? DatabaseDeployment { get; init; }
    }

    private sealed class Connections
    {
        public Connection[]? ConnectionConfigs { get; init; }
    }

    private sealed class Connection
    {
        public string? ConfigId { get; init; }
        public string? DbType { get; init; }
        public string? ConnectionString { get; init; }
        public Settings? DbSettings { get; init; }
    }

    private sealed class Settings
    {
        public bool EnableUnderLine { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class Entry
    {
        public required long Version { get; init; }
        public string? Script { get; init; }
        public string[]? CodeFirst { get; init; }
        public string[]? AddColumns { get; init; }
        public SeedDefinition? Seed { get; init; }
        public string[] Shards { get; init; } = [];
    }
}

// 清单与脚本一次性读取。校验、试跑和执行都使用同一份内容。
internal sealed class Migration(long version, string script, string sql, string[] shards, string checksum, EntityModel[]? models = null)
{
    private const string Placeholder = "{{shard}}";
    public long Version => version;
    public string Script => script;
    public string[] Shards => shards;
    public string Checksum => checksum;
    public EntityModel[] Models { get; } = models ?? [];
    public SeedPlan? Seed { get; init; }

    public static Migration Load(string directory, long version, string path, string[] shards)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
            path.Any(c => char.IsControl(c) || c is '\\' or ':') ||
            path.Split('/').Any(segment => segment is "" or "." or ".." || segment.Trim() != segment))
        {
            throw new InputError($"版本 {version} 需要相对路径的 .sql 文件，请使用 / 分隔目录。");
        }

        var file = Path.Combine(directory, path);
        if (!File.Exists(file))
        {
            throw new InputError($"版本 {version} 的脚本不存在。");
        }

        string sql;
        try
        {
            sql = File.ReadAllText(file, new UTF8Encoding(false, true)).Replace("\r\n", "\n").Replace('\r', '\n');
        }
        catch (DecoderFallbackException)
        {
            throw new InputError($"版本 {version} 的脚本需要 UTF-8 编码。");
        }
        if (string.IsNullOrWhiteSpace(sql) || sql.Contains('\0'))
        {
            throw new InputError($"版本 {version} 的脚本为空或包含空字符。");
        }

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sql.Contains(Placeholder, StringComparison.Ordinal) != (shards.Length > 0) ||
            shards.Any(s => string.IsNullOrEmpty(s) || s.Length > 64 ||
                !s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || !unique.Add(s)))
        {
            throw new InputError($"版本 {version} 的 Shards 与分表占位符不匹配、重名或含非法字符。");
        }

        var input = string.Join('\0', version.ToString(CultureInfo.InvariantCulture), path, string.Join(',', shards), sql);
        var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
        return new Migration(version, path, sql, shards, checksum);
    }

    public IEnumerable<string> Statements()
    {
        if (shards.Length == 0)
        {
            yield return sql;
        }

        foreach (var shard in shards)
        {
            yield return sql.Replace(Placeholder, shard, StringComparison.Ordinal);
        }
    }
}
