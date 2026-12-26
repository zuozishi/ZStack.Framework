using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.QingTui;

/// <summary>通用卡片。可使用结构化组件构造，也可从已有卡片 JSON 导入。</summary>
public sealed class QingTuiCard
{
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private QingTuiCard(string json) => Json = json;

    /// <summary>卡片自身的 JSON 文本，发送时写入 message.content。</summary>
    public string Json { get; }

    /// <summary>按给定顺序组合版本 1 的卡片内容。</summary>
    public static QingTuiCard Create(params QingTuiCardBlock[] blocks)
    {
        if (blocks is not { Length: > 0 } || blocks.Any(block => block is null))
        {
            throw new ArgumentException("请提供卡片布局。", nameof(blocks));
        }
        return new(JsonSerializer.Serialize(new
        {
            ver = 1,
            content = new { blocks = blocks.Select(block => block.Data) }
        }, Options));
    }

    /// <summary>导入卡片 JSON 对象，保留自定义组件。无需在调用前转义为 JSON 字符串。</summary>
    public static QingTuiCard FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object &&
                content.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array &&
                blocks.GetArrayLength() > 0 && blocks.EnumerateArray().All(block => block.ValueKind == JsonValueKind.Object))
            {
                return new(json);
            }
        }
        catch (JsonException)
        {
            // 不在异常中包含原始内容。
        }
        throw new ArgumentException("请提供包含非空 content.blocks 的卡片对象。", nameof(json));
    }
}

/// <summary>通用卡片的一块布局。</summary>
public sealed class QingTuiCardBlock
{
    private QingTuiCardBlock(object data) => Data = data;
    internal object Data { get; }

    /// <summary>分割线。</summary>
    public static QingTuiCardBlock Divider() => new(new { name = "divider" });

    /// <summary>一段普通文本或 Markdown，可在右侧放置一项组件。</summary>
    public static QingTuiCardBlock Section(string text, QingTuiCardElement? extra = null, bool markdown = false)
        => new(new
        {
            name = "section",
            text = new { name = "text", content = MessageFields.Text(text), type = markdown ? 1 : 0 },
            extra = extra?.Data
        });

    /// <summary>按顺序排列一组可交互组件。</summary>
    public static QingTuiCardBlock Actions(params QingTuiCardElement[] actions)
    {
        if (actions is not { Length: > 0 } || actions.Any(action => action is null))
        {
            throw new ArgumentException("请提供卡片操作。", nameof(actions));
        }
        return new(new { name = "actionGroup", actions = actions.Select(action => action.Data).ToArray() });
    }
}

/// <summary>通用卡片的展示或表单组件。</summary>
public sealed class QingTuiCardElement
{
    private QingTuiCardElement(object data) => Data = data;
    internal object Data { get; }

    private static object Label(string text) => new { name = "text", content = MessageFields.Text(text) };

    /// <summary>文本框。</summary>
    public static QingTuiCardElement Text(string content) => new(new { name = "textBox", text = Label(content) });

    /// <summary>图片。</summary>
    public static QingTuiCardElement Image(string url)
        => new(new { name = "imageBox", img = Icon(url) });

    /// <summary>带有可选默认值的文本输入框。</summary>
    public static QingTuiCardElement Input(string key, int lines = 1, string? defaultValue = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lines);
        return new(new
        {
            name = "textInput",
            key = MessageFields.Text(key),
            line = lines,
            defaultValue = defaultValue is null ? null : Label(defaultValue)
        });
    }

    /// <summary>日期时间选择器，传输时将默认值转换为 Unix 毫秒。</summary>
    public static QingTuiCardElement DateTimePicker(string key, DateTimeOffset? defaultValue = null)
        => new(new
        {
            name = "datetimePicker",
            key = MessageFields.Text(key),
            defaultValue = defaultValue?.ToUnixTimeMilliseconds()
        });

    /// <summary>下拉菜单。选项的键是提交值，值是显示文本。</summary>
    public static QingTuiCardElement Dropdown(string key, IReadOnlyDictionary<string, string> options,
        string? defaultValue = null)
    {
        if (options is not { Count: > 0 } ||
            (defaultValue is not null && !options.Keys.Contains(defaultValue, StringComparer.Ordinal)))
        {
            throw new ArgumentException("请提供选项，默认值必须属于选项。", nameof(options));
        }
        return new(new
        {
            name = "dropdown",
            key = MessageFields.Text(key),
            defaultValue,
            options = options.Select(option => new
            {
                name = "option",
                text = Label(option.Value),
                value = MessageFields.Text(option.Key)
            }).ToArray()
        });
    }

    /// <summary>提交当前表单或整张卡片的操作按钮。提供图标地址时生成图标链接。</summary>
    public static QingTuiCardElement Submit(string key, string text, string value, bool wholeCard = false,
        string? iconUrl = null)
        => Button(key, new
        {
            name = "action",
            text = Label(text),
            actionType = wholeCard ? 2 : 1,
            value = MessageFields.Text(value)
        }, iconUrl);

    /// <summary>打开页面的操作按钮。提供图标地址时生成图标链接。</summary>
    public static QingTuiCardElement Link(string key, string text, string url, string? iconUrl = null)
        => Button(key, new
        {
            name = "action",
            text = Label(text),
            actionType = 0,
            link = new { name = "link", url = MessageFields.Url(url) }
        }, iconUrl);

    private static object Icon(string url) => new { name = "img", imgUrl = MessageFields.Url(url) };

    private static QingTuiCardElement Button(string key, object action, string? iconUrl)
    {
        MessageFields.Text(key);
        return iconUrl is null
            ? new(new { name = "button", key, type = 0, width = 0, action })
            : new(new { name = "iconLink", key, action, icon = Icon(iconUrl) }) { IsIconLink = true };
    }

    private bool IsIconLink { get; init; }

    /// <summary>将一至两个带有图标的链接或提交操作组成一行。</summary>
    public static QingTuiCardElement IconLinks(params QingTuiCardElement[] links)
    {
        if (links is not { Length: 1 or 2 } || links.Any(link => link is not { IsIconLink: true }))
        {
            throw new ArgumentException("请提供一至两个带图标的操作。", nameof(links));
        }
        return new(new { name = "iconLinkGroup", links = links.Select(link => link.Data).ToArray() });
    }
}
