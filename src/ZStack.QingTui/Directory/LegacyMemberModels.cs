using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.QingTui;

/// <summary>历史成员接口写入方式。仅用于已经确认仍需维护旧版的部署。</summary>
public enum QingTuiLegacyMemberProtocol
{
    /// <summary>历史文档的 /single 路径和 org_list[n] 部门列表。</summary>
    Documented,

    /// <summary>旧版 ZStack 创建和删除路径不带 /single，使用 org_id 指定单个部门。</summary>
    OriginalSdk
}

/// <summary>历史表单写入字段。创建时必须提供姓名，未赋值的字段不发送。</summary>
public sealed class QingTuiLegacyMemberFields
{
    /// <summary>成员姓名。</summary>
    public string? Name { get; init; }

    /// <summary>按目标协议提供单个或多个部门 ID。</summary>
    public IReadOnlyList<string>? OrganizationIds { get; init; }

    /// <summary>工号。</summary>
    public string? EmployeeId { get; init; }

    /// <summary>备注。</summary>
    public string? Comment { get; init; }
}

/// <summary>历史查询、增量同步和通过 OpenID 查询的成员资料。</summary>
public sealed class QingTuiLegacyMember
{
    /// <summary>企业成员 ID。</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>成员姓名。</summary>
    public string? Name { get; init; }

    /// <summary>邮箱。</summary>
    public string? Mail { get; init; }

    /// <summary>头像地址。</summary>
    public string? Avatar { get; init; }

    /// <summary>备注。</summary>
    public string? Comment { get; init; }

    /// <summary>是否为访客，原始值为 yes 或 no。</summary>
    public string? Guest { get; init; }

    /// <summary>当前应用的 OpenID，取决于接口对应的返回字段。</summary>
    [JsonPropertyName("open_id")]
    public string? OpenId { get; init; }

    /// <summary>手机号。</summary>
    public string? Mobile { get; init; }

    /// <summary>平台账号 ID。</summary>
    [JsonPropertyName("account_id")]
    public string? AccountId { get; init; }

    /// <summary>部门 ID 列表。</summary>
    [JsonPropertyName("org_list")]
    public IReadOnlyList<string>? OrganizationIds { get; init; }

    /// <summary>单部门协议中的部门 ID。</summary>
    [JsonPropertyName("org_id")]
    public string? OrganizationId { get; init; }

    /// <summary>工号。历史部署可能返回数字或字符串。</summary>
    [JsonPropertyName("employee_id")]
    [JsonConverter(typeof(EmployeeIdConverter))]
    public string? EmployeeId { get; init; }
}

internal sealed class EmployeeIdConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => JsonElement.ParseValue(ref reader).GetRawText(),
            _ => throw new JsonException()
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}
