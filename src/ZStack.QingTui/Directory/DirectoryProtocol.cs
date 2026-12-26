using System.Globalization;
using System.Text.Json;

namespace ZStack.QingTui;

public sealed partial class QingTuiClient
{
    private static void CheckPage(int page, int pageSize, int limit = 100)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, limit);
    }

    private static List<KeyValuePair<string, string?>> PageQuery(int page, int pageSize, string? organizationId = null)
    {
        CheckPage(page, pageSize);
        List<KeyValuePair<string, string?>> query =
        [
            new("request_page", page.ToString(CultureInfo.InvariantCulture)),
            new("page_size", pageSize.ToString(CultureInfo.InvariantCulture))
        ];
        if (organizationId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
            query.Add(new("org_id", organizationId));
        }

        return query;
    }

    private static string SyncTime(DateTimeOffset syncTime)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(syncTime, DateTimeOffset.UnixEpoch);
        return syncTime.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
    }

    private static QingTuiDirectoryChange<T> ReadChange<T>(JsonElement entry, Func<JsonElement, T> parse)
    {
        var milliseconds = Read<long>(RequiredProperty(entry, "update_time"));
        var status = Read<int>(RequiredProperty(entry, "status"));
        if (milliseconds < 0 || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() || status is not (0 or 1))
        {
            throw InvalidResponse();
        }

        return new(parse(entry), DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), status == 1);
    }

    private static IReadOnlyList<T> ReadDirectoryList<T>(JsonElement response, string name, Func<JsonElement, T> parse)
    {
        var list = RequiredProperty(response, name);
        if (list.ValueKind != JsonValueKind.Array)
        {
            throw InvalidResponse();
        }

        return list.EnumerateArray().Select(parse).ToArray();
    }

    private static QingTuiPage<T> ReadDirectoryPage<T>(JsonElement response, Func<JsonElement, T> parse, bool followers = false)
    {
        var total = Read<int>(RequiredProperty(response, followers ? "totalCount" : "total_count"));
        var hasMore = Read<bool>(RequiredProperty(response, followers ? "hasMore" : "has_more"));
        var items = ReadDirectoryList(response, followers ? "followers" : "result_list", parse);
        if (total < items.Count || (hasMore && items.Count == 0))
        {
            throw InvalidResponse();
        }

        return new(items, total, hasMore);
    }

    private static HttpContent MemberBody(QingTuiMemberProfile profile, string? countryCode = null, string? mobile = null,
        string? userId = null, string? accountId = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Name);
        // 获取凭据期间调用方可能复用列表，延迟序列化时只发送本次校验的内容。
        var organizationList = profile.OrganizationList?.ToArray();
        var extendFieldList = profile.ExtendFieldList?.ToArray();
        if (organizationList?.Any(item => string.IsNullOrWhiteSpace(item?.OrganizationId)) == true
            || extendFieldList?.Any(item => string.IsNullOrWhiteSpace(item?.FieldCode)) == true)
        {
            throw new ArgumentException("部门 ID 和扩展字段编码不能为空。", nameof(profile));
        }

        return JsonBody(new
        {
            userId,
            accountId,
            countryCode,
            mobile,
            profile.Name,
            profile.Email,
            profile.JobNumber,
            profile.Comment,
            organizationList,
            extendFieldList
        });
    }
}
