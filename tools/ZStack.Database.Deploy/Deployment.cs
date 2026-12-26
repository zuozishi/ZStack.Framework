using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy;

internal sealed record Deployment(string Source, string Database, IReadOnlyList<Migration> Migrations)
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
        var database = SelectDatabase(config, request, Path.GetDirectoryName(configPath)!);
        var manifest = manifestPath == configPath ? config : Read(manifestPath);
        var entries = manifest.DatabaseDeployment;
        if (entries is null || !entries.TryGetValue(request.Source, out var scripts) || scripts is not { Length: > 0 })
        {
            throw new InputError("DatabaseDeployment 中缺少指定数据源的迁移清单。");
        }

        var migrations = new List<Migration>();
        var directory = Path.GetDirectoryName(manifestPath)!;
        long previous = 0;
        foreach (var entry in scripts)
        {
            if (entry is null || entry.Version <= previous)
            {
                throw new InputError("迁移 Version 必须是严格递增且不重复的正整数。");
            }

            migrations.Add(Migration.Load(directory, entry.Version, entry.Script, entry.Shards));
            previous = entry.Version;
        }

        if (request.Target is { } target && !migrations.Any(m => m.Version == target))
        {
            throw new InputError("--to 必须指定清单中存在的版本。");
        }

        return new Deployment(request.Source, database, migrations);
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

    private static string SelectDatabase(Document config, Request request, string directory)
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

        if (!string.Equals(selected.DbType, "Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            throw new InputError("当前工具只支持 DbType 为 Sqlite 的文件库。");
        }

        try
        {
            // 与运行库保持一致，避免同一连接串通过多个文件名别名指向不同目标。
            var options = new DbConnectionStringBuilder { ConnectionString = selected.ConnectionString };
            if (new[] { "Data Source", "DataSource", "Filename" }.Count(options.ContainsKey) != 1 ||
                (options.TryGetValue("Mode", out var mode) &&
                 mode.ToString()?.ToUpperInvariant() is not ("READWRITE" or "READONLY")))
            {
                throw new InputError("请指定唯一的 SQLite 文件，Mode 仅支持 ReadWrite 或 ReadOnly。");
            }

            var connection = new SqliteConnectionStringBuilder(selected.ConnectionString);
            var file = connection.DataSource;
            if (string.IsNullOrWhiteSpace(file) || file == ":memory:" ||
                file.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(connection.Password) ||
                !string.IsNullOrEmpty(connection.Vfs))
            {
                throw new InputError("请指定普通 SQLite 文件路径。内存库、URI、密码及自定义 VFS 不受支持。");
            }

            if (connection.Mode == SqliteOpenMode.ReadOnly && request.Command == "apply")
            {
                throw new InputError("该数据源为只读，不能部署。");
            }

            return Path.GetFullPath(file, directory);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new InputError("所选数据源的 ConnectionString 无效。");
        }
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
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class Entry
    {
        public required long Version { get; init; }
        public required string Script { get; init; }
        public string[] Shards { get; init; } = [];
    }
}

// 清单与脚本一次性读取。校验、试跑和执行都使用同一份内容。
internal sealed class Migration(long version, string script, string sql, string[] shards, string checksum)
{
    private const string Placeholder = "{{shard}}";
    public long Version => version;
    public string Script => script;
    public string[] Shards => shards;
    public string Checksum => checksum;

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
