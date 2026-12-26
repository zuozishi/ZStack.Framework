using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace ZStack.QingTui;

public sealed partial class QingTuiClient
{
    private const string MembersPath = "/team/user";

    /// <summary>根据企业成员 ID 读取现行成员资料。</summary>
    public async Task<QingTuiMember> GetMemberAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var data = await GetMemberDataAsync(MembersPath, [new("userId", userId)], cancellationToken);
        var member = ReadMember(data);
        return member.UserId == userId ? member : throw InvalidResponse();
    }

    /// <summary>
    /// 查看一页成员。页码从 1 开始。省略部门查询全员，指定 root 查询第一级。
    /// 包含部门或扩展字段时每页最多 100 条，其他情况最多 1000 条。
    /// </summary>
    public async Task<IReadOnlyList<QingTuiMember>> GetMembersAsync(int page, int pageSize,
        string? organizationId = null, bool needOrganization = false, bool needExtendField = false,
        CancellationToken cancellationToken = default)
    {
        CheckPage(page, pageSize, needOrganization || needExtendField ? 100 : 1000);
        List<KeyValuePair<string, string?>> query =
        [
            new("page", page.ToString(CultureInfo.InvariantCulture)),
            new("size", pageSize.ToString(CultureInfo.InvariantCulture)),
            new("needOrganization", needOrganization ? "true" : "false"),
            new("needExtendField", needExtendField ? "true" : "false")
        ];
        if (organizationId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
            query.Add(new("organizationId", organizationId));
        }

        var data = await GetMemberDataAsync(MembersPath + "/list", query, cancellationToken);
        var result = ReadDirectoryList(data, "list", ReadMember);
        return result.Count <= pageSize ? result : throw InvalidResponse();
    }

    /// <summary>
    /// 逐页读取现行成员，直到明确收到空数组。出现重复成员或用完页数预算仍未到达空页时抛出异常。
    /// 结果不提供快照一致性，不应根据某次读取缺少某个成员推断其已离职。
    /// </summary>
    public async IAsyncEnumerable<QingTuiMember> EnumerateMembersAsync(int maxPages, int pageSize = 100,
        string? organizationId = null, bool needOrganization = false, bool needExtendField = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; ; page++)
        {
            var members = await GetMembersAsync(page, pageSize, organizationId, needOrganization, needExtendField, cancellationToken);
            if (members.Count == 0)
            {
                yield break;
            }

            foreach (var member in members)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add(member.UserId))
                {
                    throw InvalidResponse();
                }
                yield return member;
            }
            if (page == maxPages)
            {
                throw new InvalidOperationException("读取成员已达到请求页数上限，未确认末页。");
            }
        }
    }

    /// <summary>按一组手机号查询企业成员 ID。结果按返回的手机号关联，不依赖数组顺序。</summary>
    public async Task<IReadOnlyList<QingTuiMobileUser>> GetUserIdsByMobileAsync(IEnumerable<string> mobiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mobiles);
        var query = mobiles.Select(value => new KeyValuePair<string, string?>("mobileList", value)).ToArray();
        if (query.Length == 0 || query.Any(entry => string.IsNullOrWhiteSpace(entry.Value)))
        {
            throw new ArgumentException("请提供至少一个手机号，且不能包含空值。", nameof(mobiles));
        }

        var data = await GetMemberDataAsync(MembersPath + "/userid/list", query, cancellationToken);
        return ReadDirectoryList(data, "list", item => new QingTuiMobileUser
        {
            Mobile = RequiredString(item, "mobile"),
            UserId = RequiredString(item, "userId")
        });
    }

    /// <summary>通过国家代码和手机号创建成员，返回企业成员 ID。</summary>
    public async Task<string> CreateMemberAsync(string countryCode, string mobile, QingTuiMemberProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(countryCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(mobile);
        var response = await RequestAsync(HttpMethod.Post, MembersPath, cancellationToken,
            MemberBody(profile, countryCode, mobile), requireCode: true);
        return RequiredString(RequiredProperty(response, "data"), "userId");
    }

    /// <summary>更新成员。调用方需根据目标部署明确指定 userId 或 accountId，失败时不会换字段重试。</summary>
    public Task UpdateMemberAsync(string id, QingTuiMemberIdField idField, QingTuiMemberProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var body = idField switch
        {
            QingTuiMemberIdField.UserId => MemberBody(profile, userId: id),
            QingTuiMemberIdField.AccountId => MemberBody(profile, accountId: id),
            _ => throw new ArgumentOutOfRangeException(nameof(idField))
        };
        return RequestAsync(HttpMethod.Put, MembersPath, cancellationToken, body, requireCode: true);
    }

    /// <summary>删除企业成员。通过 DELETE 请求体传递 userId。</summary>
    public Task DeleteMemberAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return RequestAsync(HttpMethod.Delete, MembersPath, cancellationToken, JsonBody(new { userId }), requireCode: true);
    }

    private async Task<JsonElement> GetMemberDataAsync(string path, IEnumerable<KeyValuePair<string, string?>> query,
        CancellationToken cancellationToken)
    {
        var response = await RequestAsync(HttpMethod.Get, path, cancellationToken, query: query,
            canRetry: true, requireCode: true);
        return RequiredProperty(response, "data");
    }

    private static QingTuiMember ReadMember(JsonElement item)
    {
        var member = Read<QingTuiMember>(item);
        if (string.IsNullOrWhiteSpace(member.UserId)
            || member.OrganizationList?.Any(entry => string.IsNullOrWhiteSpace(entry?.OrganizationId)) == true
            || member.ExtendFieldList?.Any(entry => string.IsNullOrWhiteSpace(entry?.FieldCode)) == true)
        {
            throw InvalidResponse();
        }

        return member;
    }
}
