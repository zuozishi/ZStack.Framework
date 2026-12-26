using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;
using ZStack.SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed record EntityModel(Type Type, string Table, DbType Provider, bool Underline, EntityColumnInfo[] Columns)
{
    public EntityColumnInfo[] Added { get; init; } = [];
}

internal sealed class ModelCatalog(Request request, DbType provider, bool underline) : IDisposable
{
    private readonly Dictionary<string, EntityModel> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly MemoryCache _metadata = new(new MemoryCacheOptions());
    private Assembly? _assembly;
    private SqlSugarClient? _client;

    public Migration Load(long version, string[] names, bool adding = false)
    {
        if (string.IsNullOrWhiteSpace(request.Assembly) ||
            !request.Assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || !File.Exists(request.Assembly))
        {
            throw new InputError("CodeFirst 需要用 --assembly 显式提供可信实体 DLL。");
        }

        try
        {
            // 只有命令行可以选择可执行程序集。清单只能列出该程序集中的完整类型名。
            _assembly ??= Assembly.LoadFrom(Path.GetFullPath(request.Assembly));
            _client ??= CreateClient(provider, underline, _metadata);
            var models = new List<EntityModel>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mapping = new List<object>();
            foreach (var name in names)
            {
                var type = string.IsNullOrWhiteSpace(name) ? null : _assembly.GetType(name);
                if (type is not { IsClass: true, IsAbstract: false, IsVisible: true, IsGenericType: false } ||
                    type.Assembly != _assembly || type.FullName != name || !type.IsDefined(typeof(SugarTable), false))
                {
                    throw new InputError($"版本 {version} 需指定带 SugarTable 的公开、非抽象、非泛型实体完整名称。");
                }

                CheckSource(type);
                var info = _client.EntityMaintenance.GetEntityInfo(type);
                var table = info.DbTableName;
                var columns = info.Columns.Where(c => !c.IsIgnore).ToArray();
                if (!Identifier(table) || !seen.Add(table) || columns.Length == 0 ||
                    columns.Any(c => !Identifier(c.DbColumnName)) ||
                    columns.Select(c => c.DbColumnName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
                {
                    throw new InputError($"版本 {version} 的表名或列名无效、重复或没有可映射列。");
                }

                var model = new EntityModel(type, table, provider, underline, columns);
                if (adding)
                {
                    if (!_tables.TryGetValue(table, out var previous))
                    {
                        throw new InputError($"版本 {version} 的 AddColumns 需要此前 CodeFirst 声明的同名表。");
                    }

                    model = model with { Added = NewColumns(version, previous, model) };
                }
                else if (_tables.ContainsKey(table))
                {
                    throw new InputError($"版本 {version} 的表已在清单中声明。新增可空列请使用 AddColumns。");
                }

                _tables[table] = model;
                models.Add(model);
                // 使用实际映射与属性建立指纹。其他实体、程序集版本和构建路径不影响已有版本。
                mapping.Add(new
                {
                    name,
                    table,
                    Attributes = SugarAttributes(type),
                    Columns = columns.Select(Describe).ToArray()
                });
            }

            // 创建表的指纹格式保持与旧清单兼容。
            var bytes = adding
                ? JsonSerializer.SerializeToUtf8Bytes(new { version, operation = "AddColumns", provider = provider.ToString(), underline, mapping })
                : JsonSerializer.SerializeToUtf8Bytes(new { version, provider = provider.ToString(), underline, mapping });
            return new Migration(version, adding ? "AddColumns" : "CodeFirst", "", [],
                Convert.ToHexString(SHA256.HashData(bytes)), models.ToArray());
        }
        catch (Exception ex) when (ex is not InputError)
        {
            throw new InputError($"版本 {version} 加载实体失败，请检查 DLL、目标框架、依赖和 SqlSugar 映射。");
        }
    }

    private static object Describe(EntityColumnInfo c) => new
    {
        c.DbColumnName,
        ClrType = c.PropertyInfo.PropertyType.ToString(),
        c.Length,
        c.DecimalDigits,
        c.DataType,
        c.IsPrimarykey,
        c.IsIdentity,
        c.IsNullable,
        c.DefaultValue,
        Attributes = SugarAttributes(c.PropertyInfo)
    };

    private static EntityColumnInfo[] NewColumns(long version, EntityModel previous, EntityModel model)
    {
        var columns = model.Columns.ToDictionary(c => c.DbColumnName, StringComparer.Ordinal);
        if (previous.Table != model.Table || !SugarAttributes(previous.Type).SequenceEqual(SugarAttributes(model.Type)))
        {
            throw new InputError($"版本 {version} 不允许更改表名、表属性或索引定义。");
        }

        foreach (var old in previous.Columns)
        {
            if (!columns.Remove(old.DbColumnName, out var current) ||
                JsonSerializer.Serialize(Describe(old)) != JsonSerializer.Serialize(Describe(current)))
            {
                throw new InputError($"版本 {version} 的 AddColumns 不允许删除、重命名或更改已声明列。");
            }
        }

        if (columns.Count == 0)
        {
            throw new InputError($"版本 {version} 没有新增列。");
        }

        foreach (var column in columns.Values)
        {
            ModelSql.AdditionType(model.Provider, column, version);
        }

        return columns.Values.ToArray();
    }

    public Migration Seed(long version, SeedDefinition seed)
    {
        if (_assembly is null)
        {
            throw new InputError($"版本 {version} 的 Seed 需要此前的 CodeFirst 实体版本。");
        }

        try
        {
            var plan = SeedPlan.Load(version, _assembly, _tables.Values, seed);
            var model = plan.Model;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version,
                operation = "Seed",
                provider = provider.ToString(),
                underline,
                seed.Source,
                seed.Mode,
                seed.UpdateColumns,
                entity = model.Type.FullName,
                table = model.Table,
                columns = model.Columns.Select(Describe),
                plan.Rows
            });
            return new Migration(version, "Seed", "", [], Convert.ToHexString(SHA256.HashData(bytes)), [model])
            {
                Seed = plan
            };
        }
        catch (Exception ex) when (ex is not InputError)
        {
            throw new InputError($"版本 {version} 的 Seed 无法读取，请检查种子类型、Rows 和映射。");
        }
    }

    private void CheckSource(Type type)
    {
        var system = type.CustomAttributes.Any(a => a.AttributeType.FullName == "ZStack.SqlSugar.SysTableAttribute");
        var tenant = type.GetCustomAttribute<TenantAttribute>(false);
        var source = system ? "Main" : Convert.ToString(tenant?.configId, CultureInfo.InvariantCulture);
        if ((system || tenant is not null) && source != request.Source)
        {
            throw new InputError("CodeFirst 实体的 SysTable 或 Tenant 归属与选定数据源不一致。");
        }
    }

    private static string[] SugarAttributes(MemberInfo member) => member.CustomAttributes
        .Where(a => a.AttributeType.Assembly == typeof(SugarTable).Assembly)
        .Select(a => a.ToString()).ToArray();

    private static bool Identifier(string name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 63 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
        !name.StartsWith("__zstack_", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

    internal static SqlSugarClient CreateClient(DbType type, bool useUnderline, MemoryCache metadata)
    {
        var services = new ConfigureExternalServices { ReflectionInoCacheService = new SqlSugarCache(metadata) };
        if (useUnderline)
        {
            EntityMapping.UseUnderLine(services);
        }

        var nameService = services.EntityNameService;
        services.EntityNameService = (model, table) =>
        {
            nameService?.Invoke(model, table);
            table.IsDisabledDelete = true;
            table.IsDisabledUpdateAll = true;
        };

        return new SqlSugarClient(new ConnectionConfig
        {
            DbType = type,
            // 部分驱动释放元数据客户端时也会构造连接。此阶段不使用目标连接串。
            ConnectionString = type switch
            {
                DbType.Sqlite => "Data Source=:memory:",
                DbType.PostgreSQL or DbType.Kdbndp => "Host=metadata.invalid",
                DbType.MySql => "Server=metadata.invalid",
                _ => "Data Source=metadata.invalid"
            },
            MoreSettings = EntityMapping.MoreSettings(type),
            InitKeyType = InitKeyType.Attribute,
            IsAutoCloseConnection = false,
            ConfigureExternalServices = services
        });
    }

    public void Dispose()
    {
        _client?.Dispose();
        _metadata.Dispose();
    }
}
