using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using ZStack.Serialization.Json;

namespace JsonDemo;

// 随示例提供，只有同时启用 OpenAPI 的应用需要这段映射。
public sealed class TimeSchemaTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        // 路由、查询字符串和请求头不经 System.Text.Json 绑定。
        if (context.ParameterDescription?.Source is { } source && source != BindingSource.Body)
        {
            return Task.CompletedTask;
        }

        var info = context.JsonTypeInfo;
        var underlying = Nullable.GetUnderlyingType(info.Type);
        var type = underlying ?? info.Type;
        if (type != typeof(DateTime) && type != typeof(DateTimeOffset))
        {
            return Task.CompletedTask;
        }

        var converter = context.JsonPropertyInfo?.CustomConverter
            ?? info.Options.Converters.FirstOrDefault(c => c.CanConvert(info.Type))
            ?? info.Options.GetTypeInfo(type).Converter;
        if (converter is IZStackJsonTimeConverter time)
        {
            var unix = time.UnixTimeUnit.HasValue;
            var kind = unix ? JsonSchemaType.Integer : JsonSchemaType.String;
            schema.Type = underlying is null ? kind : kind | JsonSchemaType.Null;
            schema.Format = unix ? "int64" : null;
            schema.Description ??= time.UnixTimeUnit switch
            {
                UnixTimeUnit.Seconds => "Unix 时间戳（秒）",
                UnixTimeUnit.Milliseconds => "Unix 时间戳（毫秒）",
                _ => $"日期时间格式 {time.DateTimeFormat}"
            };
        }
        return Task.CompletedTask;
    }
}
