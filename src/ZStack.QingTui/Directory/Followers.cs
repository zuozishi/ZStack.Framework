namespace ZStack.QingTui;

public sealed partial class QingTuiClient
{
    /// <summary>按页读取当前应用的关注者 OpenID。</summary>
    public async Task<QingTuiPage<string>> GetPagedFollowersAsync(int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var response = await RequestAsync(HttpMethod.Get, "/v1/app/followers", cancellationToken,
            query: PageQuery(page, pageSize), canRetry: true);
        return ReadDirectoryPage(response, item =>
        {
            var openId = Read<string>(item);
            return !string.IsNullOrWhiteSpace(openId) ? openId : throw InvalidResponse();
        }, followers: true);
    }

    /// <summary>将企业成员 ID 转为当前应用的 OpenID。</summary>
    public async Task<string> GetOpenIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var response = await RequestAsync(HttpMethod.Get, "/team/member/openid/get", cancellationToken,
            query: [new("user_id", userId)], canRetry: true);
        return RequiredString(response, "open_id");
    }

    /// <summary>通过当前应用的 OpenID 获取成员资料。此接口采用历史成员字段格式。</summary>
    public async Task<QingTuiLegacyMember> GetMemberByOpenIdAsync(string openId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(openId);
        var response = await RequestAsync(HttpMethod.Get, "/team/member/openid/detail", cancellationToken,
            query: [new("open_id", openId)], canRetry: true);
        return ReadLegacyMember(response);
    }
}
