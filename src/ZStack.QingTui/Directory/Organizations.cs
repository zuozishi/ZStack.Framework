using System.Globalization;
using System.Text.Json;

namespace ZStack.QingTui;

public sealed partial class QingTuiClient
{
    /// <summary>根据企业号获取企业 ID。</summary>
    public async Task<string> GetDomainIdAsync(string number, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        return await RequestAsync("domain.get", HttpMethod.Get, "/team/domain/id/get", cancellationToken,
            static response => RequiredString(response, "domainId"),
            query: [new("number", number)], canRetry: true);
    }

    /// <summary>读取部门列表。省略父部门可查询全部部门，指定 root 则查询顶层部门。</summary>
    public async Task<QingTuiPage<QingTuiOrganization>> GetOrganizationsAsync(int page, int pageSize,
        string? parentId = null, CancellationToken cancellationToken = default)
    {
        return await RequestAsync("organization.list", HttpMethod.Get, "/team/org/paged", cancellationToken,
            static response => ReadDirectoryPage(response, ReadOrganization),
            query: PageQuery(page, pageSize, parentId), canRetry: true);
    }

    /// <summary>获取单个部门的详细资料。不能用 root 查询。</summary>
    public async Task<QingTuiOrganization> GetOrganizationAsync(string organizationId,
        CancellationToken cancellationToken = default)
    {
        CheckOrganizationId(organizationId);
        return await RequestAsync("organization.get", HttpMethod.Get, "/team/org/detail", cancellationToken, response =>
        {
            var organization = ReadOrganization(response);
            return organization.Id == organizationId ? organization : throw InvalidResponse();
        }, query: [new("org_id", organizationId)], canRetry: true);
    }

    /// <summary>查询从指定时间（含）起的部门变更和删除。平台使用 Unix 毫秒。</summary>
    public async Task<IReadOnlyList<QingTuiDirectoryChange<QingTuiOrganization>>> GetOrganizationChangesAsync(
        DateTimeOffset syncTime, CancellationToken cancellationToken = default)
    {
        return await RequestAsync("organization.sync", HttpMethod.Get, "/team/org/sync", cancellationToken,
            static response => ReadDirectoryList(response, "list", item => ReadChange(item, ReadOrganization)),
            query: [new("sync_time", SyncTime(syncTime))], canRetry: true);
    }

    /// <summary>创建部门并返回其 ID。顶层部门的 parentId 为 root。</summary>
    public async Task<string> CreateOrganizationAsync(string parentId, string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var form = new FormUrlEncodedContent([new("parent_id", parentId), new("name", name)]);
        return await RequestAsync("organization.create", HttpMethod.Post, "/team/org/create", cancellationToken,
            static response => RequiredString(response, "org_id"), form);
    }

    /// <summary>更改部门名称或顺序。可选择由平台自动调整冲突的排序值。</summary>
    public Task UpdateOrganizationAsync(string organizationId, string? name = null, int? sequence = null,
        bool? autoSequence = null, CancellationToken cancellationToken = default)
    {
        CheckOrganizationId(organizationId);
        if (name is null && sequence is null)
        {
            throw new ArgumentException("请提供部门名称或排序值。");
        }
        List<KeyValuePair<string, string>> fields = [new("org_id", organizationId)];
        if (name is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            fields.Add(new("name", name));
        }
        if (sequence.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sequence.Value, nameof(sequence));
            fields.Add(new("sequence", sequence.Value.ToString(CultureInfo.InvariantCulture)));
        }
        if (autoSequence.HasValue)
        {
            fields.Add(new("autoSequence", autoSequence.Value ? "true" : "false"));
        }

        return CommandAsync("organization.update", HttpMethod.Post, "/team/org/update", cancellationToken,
            new FormUrlEncodedContent(fields));
    }

    /// <summary>删除没有成员和下级部门的部门。</summary>
    public Task DeleteOrganizationAsync(string organizationId, CancellationToken cancellationToken = default)
    {
        CheckOrganizationId(organizationId);
        return CommandAsync("organization.delete", HttpMethod.Post, "/team/org/delete", cancellationToken,
            new FormUrlEncodedContent([new("org_id", organizationId)]));
    }

    private static void CheckOrganizationId(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId == "root")
        {
            throw new ArgumentException("请指定实际部门的 ID。", nameof(organizationId));
        }
    }

    private static QingTuiOrganization ReadOrganization(JsonElement item)
    {
        var value = Read<QingTuiOrganization>(item);
        return !string.IsNullOrWhiteSpace(value.Id) ? value : throw InvalidResponse();
    }
}
