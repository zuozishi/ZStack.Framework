using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.QingTui;

/// <summary>带总数和下一页标记的部门、历史成员或关注者查询结果。</summary>
public sealed record QingTuiPage<T>(IReadOnlyList<T> Items, int TotalCount, bool HasMore);

/// <summary>从指定时间（含）发生的变更。IsPresent 为 false 表示成员已离开企业或部门已被删除。</summary>
public sealed record QingTuiDirectoryChange<T>(T Item, DateTimeOffset UpdateTime, bool IsPresent);

/// <summary>手机号与企业成员标识的对应关系。</summary>
public sealed class QingTuiMobileUser
{
    /// <summary>平台返回的手机号。</summary>
    public required string Mobile { get; init; }

    /// <summary>企业成员 ID。</summary>
    public required string UserId { get; init; }
}

/// <summary>更新成员使用的标识字段。根据目标部署确定，客户端只发送选定的字段。</summary>
public enum QingTuiMemberIdField
{
    /// <summary>使用参数表中的 userId。</summary>
    UserId,

    /// <summary>使用更新示例中的 accountId。</summary>
    AccountId
}

/// <summary>成员在某一部门的任职信息。</summary>
public sealed class QingTuiMembership
{
    /// <summary>部门 ID。</summary>
    public required string OrganizationId { get; init; }

    /// <summary>部门内排序。线上成员接口使用拼写 sequnce。</summary>
    [JsonPropertyName("sequnce")]
    [JsonConverter(typeof(MemberSequenceConverter))]
    public BigInteger? Sequence { get; init; }

    /// <summary>是否为主部门。</summary>
    public bool? Master { get; init; }

    /// <summary>职务。</summary>
    public string? Duty { get; init; }
}

internal sealed class MemberSequenceConverter : JsonConverter<BigInteger?>
{
    public override BigInteger? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.TokenType == JsonTokenType.String
            ? reader.GetString()
            : JsonElement.ParseValue(ref reader).GetRawText();
        return BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, BigInteger? value, JsonSerializerOptions options)
        => writer.WriteRawValue(value!.Value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>由企业定义的成员扩展字段。</summary>
public sealed class QingTuiMemberField
{
    /// <summary>扩展字段编码。</summary>
    public required string FieldCode { get; init; }

    /// <summary>字符串、数字或结构化 JSON 值。</summary>
    public JsonElement? FieldValue { get; init; }
}

/// <summary>成员资料。写入时必须提供姓名。未赋值的可选字段省略，显式传入的空数组将发送给平台。</summary>
public class QingTuiMemberProfile
{
    /// <summary>姓名。</summary>
    public string? Name { get; init; }

    /// <summary>邮箱。</summary>
    public string? Email { get; init; }

    /// <summary>工号，保留前导零。</summary>
    public string? JobNumber { get; init; }

    /// <summary>个人描述。</summary>
    public string? Comment { get; init; }

    /// <summary>部门归属和任职信息，查询时需开启 needOrganization。</summary>
    public IReadOnlyList<QingTuiMembership>? OrganizationList { get; init; }

    /// <summary>企业自定义字段，查询时需开启 needExtendField。</summary>
    public IReadOnlyList<QingTuiMemberField>? ExtendFieldList { get; init; }
}

/// <summary>现行成员接口返回的企业成员。</summary>
public sealed class QingTuiMember : QingTuiMemberProfile
{
    /// <summary>企业成员 ID，发送消息前需转换为当前应用的 OpenID。</summary>
    public required string UserId { get; init; }

    /// <summary>电话国家代码。</summary>
    public string? CountryCode { get; init; }

    /// <summary>手机号。</summary>
    public string? Mobile { get; init; }

    /// <summary>头像地址。</summary>
    public string? Avatar { get; init; }
}

/// <summary>部门资料。变更中的已删除部门可能不含完整资料。</summary>
public sealed class QingTuiOrganization
{
    /// <summary>部门 ID。</summary>
    public required string Id { get; init; }

    /// <summary>部门名称。</summary>
    public string? Name { get; init; }

    /// <summary>上级部门 ID。顶层部门的上级是 root。</summary>
    [JsonPropertyName("parent_id")]
    public string? ParentId { get; init; }

    /// <summary>显示顺序。</summary>
    public int? Sequence { get; init; }

    /// <summary>部门层级。</summary>
    public int? Grade { get; init; }
}
