using System.Globalization;
using System.Text.Json;

namespace ZStack.QingTui;

public sealed partial class QingTuiClient
{
    /// <summary>按成员 ID 获取历史接口返回的资料。</summary>
    public async Task<QingTuiLegacyMember> GetLegacyMemberAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return await RequestAsync("legacy_member.get", HttpMethod.Get, "/team/member/detail", cancellationToken, response =>
        {
            var member = ReadLegacyMember(response);
            return member.UserId == userId ? member : throw InvalidResponse();
        }, query: [new("user_id", userId)], canRetry: true);
    }

    /// <summary>按历史协议读取成员。省略部门读取全部成员，提供部门 ID 时只查询该部门的直接成员。</summary>
    public async Task<QingTuiPage<QingTuiLegacyMember>> GetLegacyMembersAsync(int page, int pageSize,
        string? organizationId = null, CancellationToken cancellationToken = default)
    {
        var path = organizationId is null ? "/team/member/all/paged" : "/team/member/org/paged";
        return await RequestAsync("legacy_member.list", HttpMethod.Get, path, cancellationToken,
            static response => ReadDirectoryPage(response, ReadLegacyMember),
            query: PageQuery(page, pageSize, organizationId), canRetry: true);
    }

    /// <summary>读取从指定时间（含）开始的成员变更，包括退出企业的记录。翻页时请保持同一起点。</summary>
    public async Task<QingTuiPage<QingTuiDirectoryChange<QingTuiLegacyMember>>> GetLegacyMemberChangesAsync(
        DateTimeOffset syncTime, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = PageQuery(page, pageSize);
        query.Add(new("sync_time", SyncTime(syncTime)));
        return await RequestAsync("legacy_member.sync", HttpMethod.Get, "/team/member/sync", cancellationToken,
            static response => ReadDirectoryPage(response, item => ReadChange(item, ReadLegacyMember)),
            query: query, canRetry: true);
    }

    /// <summary>按指定历史表单协议创建成员，只向已确认支持此协议的平台提交初始密码。</summary>
    public async Task<string> CreateLegacyMemberAsync(QingTuiLegacyMemberProtocol protocol, string mobile, string password,
        QingTuiLegacyMemberFields member, string? mail = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentException.ThrowIfNullOrWhiteSpace(member.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(mobile);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var path = protocol switch
        {
            QingTuiLegacyMemberProtocol.Documented => "/team/member/create/single",
            QingTuiLegacyMemberProtocol.OriginalSdk => "/team/member/create",
            _ => throw new ArgumentOutOfRangeException(nameof(protocol))
        };

        var fields = LegacyFields(protocol, member);
        fields.Add(new("mobile", mobile));
        fields.Add(new("password", password));
        if (mail is not null)
        {
            fields.Add(new("mail", mail));
        }

        return await RequestAsync("legacy_member.create", HttpMethod.Post, path, cancellationToken,
            static response => RequiredString(response, "user_id"), new FormUrlEncodedContent(fields));
    }

    /// <summary>按指定历史表单协议修改成员。仅提交已赋值的字段。</summary>
    public Task UpdateLegacyMemberAsync(QingTuiLegacyMemberProtocol protocol, string userId,
        QingTuiLegacyMemberFields member, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(member);
        if (!Enum.IsDefined(protocol))
        {
            throw new ArgumentOutOfRangeException(nameof(protocol));
        }

        var fields = LegacyFields(protocol, member);
        if (fields.Count == 0)
        {
            throw new ArgumentException("请指定要更新的字段。", nameof(member));
        }
        fields.Add(new("user_id", userId));
        return CommandAsync("legacy_member.update", HttpMethod.Post, "/team/member/update/single", cancellationToken,
            new FormUrlEncodedContent(fields));
    }

    /// <summary>按指定历史表单协议删除企业成员。</summary>
    public Task DeleteLegacyMemberAsync(QingTuiLegacyMemberProtocol protocol, string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var path = protocol switch
        {
            QingTuiLegacyMemberProtocol.Documented => "/team/member/delete/single",
            QingTuiLegacyMemberProtocol.OriginalSdk => "/team/member/delete",
            _ => throw new ArgumentOutOfRangeException(nameof(protocol))
        };
        return CommandAsync("legacy_member.delete", HttpMethod.Post, path, cancellationToken,
            new FormUrlEncodedContent([new("user_id", userId)]));
    }

    private static QingTuiLegacyMember ReadLegacyMember(JsonElement item)
    {
        var member = Read<QingTuiLegacyMember>(item);
        return !string.IsNullOrWhiteSpace(member.UserId) ? member : throw InvalidResponse();
    }

    private static List<KeyValuePair<string, string>> LegacyFields(QingTuiLegacyMemberProtocol protocol,
        QingTuiLegacyMemberFields member)
    {
        List<KeyValuePair<string, string>> fields = [];
        if (member.Name is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(member.Name);
            fields.Add(new("name", member.Name));
        }
        if (member.Comment is not null)
        {
            fields.Add(new("comment", member.Comment));
        }
        if (member.EmployeeId is not null)
        {
            fields.Add(new("employee_id", member.EmployeeId));
        }
        if (member.OrganizationIds is { } ids)
        {
            if (ids.Count == 0 || ids.Any(string.IsNullOrWhiteSpace))
            {
                throw new ArgumentException("历史成员接口的部门列表和部门 ID 不能为空。", nameof(member));
            }
            if (protocol == QingTuiLegacyMemberProtocol.OriginalSdk && ids.Count != 1)
            {
                throw new ArgumentException("旧版客户端的 org_id 只能指定一个部门。", nameof(member));
            }

            for (var i = 0; i < ids.Count; i++)
            {
                var key = protocol == QingTuiLegacyMemberProtocol.OriginalSdk
                    ? "org_id" : $"org_list[{i.ToString(CultureInfo.InvariantCulture)}]";
                fields.Add(new(key, ids[i]));
            }
        }

        return fields;
    }
}
