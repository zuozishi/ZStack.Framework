using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace ZStack.Logging.Serilog;

// 日志渲染会读取原始属性和 Exception。先构造新事件，避免在正文、JSON、文件和扩展输出中各漏一份。
internal sealed partial class RedactingSink(Logger output, HashSet<string> extraNames)
    : ILogEventSink, IDisposable, IAsyncDisposable
{
    private const string Mask = "[REDACTED]";
    private static readonly ScalarValue Hidden = new(Mask);
    private static readonly MessageTemplate HiddenMessage = new MessageTemplateParser().Parse(Mask);

    public void Emit(LogEvent logEvent)
    {
        // 只检查模板的字面量。{Password:l} 中的冒号属于格式说明，字段值由 Clean 单独处理。
        var unsafeMessage = logEvent.MessageTemplate.Tokens.Any(t => t is TextToken text && HasSensitiveText(text.Text));
        var clean = new LogEvent(logEvent.Timestamp, logEvent.Level, null,
            unsafeMessage ? HiddenMessage : logEvent.MessageTemplate,
            logEvent.Properties.Select(p => new LogEventProperty(p.Key,
                unsafeMessage ? Hidden : Clean(p.Key, p.Value))),
            logEvent.TraceId.GetValueOrDefault(), logEvent.SpanId.GetValueOrDefault());

        if (clean.Properties.TryGetValue(Constants.SourceContextPropertyName, out var source)
            && source is ScalarValue { Value: string name })
        {
            clean.AddPropertyIfAbsent(new LogEventProperty("ShortSourceContext",
                new ScalarValue(name[(name.LastIndexOf('.') + 1)..])));
        }
        if (logEvent.Exception is { } exception)
        {
            clean.AddOrUpdateProperty(new LogEventProperty("ExceptionType", new ScalarValue(exception.GetType().FullName)));
        }
        output.Write(clean);
    }

    private LogEventPropertyValue Clean(string? name, LogEventPropertyValue value)
    {
        if (name is not null && (extraNames.Contains(name) || SensitiveName().IsMatch(name)))
        {
            return Hidden;
        }
        return value switch
        {
            StructureValue obj => new StructureValue(obj.Properties.Select(p =>
                new LogEventProperty(p.Name, Clean(p.Name, p.Value))), obj.TypeTag),
            SequenceValue items => new SequenceValue(items.Elements.Select(item => Clean(null, item))),
            DictionaryValue map => new DictionaryValue(map.Elements.Select(pair =>
                KeyValuePair.Create(pair.Key, Clean(pair.Key.Value as string, pair.Value)))),
            ScalarValue { Value: string text } when HasSensitiveText(text) => Hidden,
            ScalarValue { Value: Uri uri } when HasSensitiveText(uri.OriginalString) => Hidden,
            ScalarValue { Value: Exception } => Hidden,
            _ => value
        };
    }

    // Scope 还可能保存 BeginScope 的预渲染字符串。保留单独绑定的作用域字段，屏蔽整段副本。
    [GeneratedRegex(@"(?:password|passwd|pwd|secret|token|ticket|api[_-]?key|authorization|cookie|connection[_-]?strings?|signature|headers?|query(?:string)?|body|exception(?:detail)?|^scope)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SensitiveName();

    private static bool HasSensitiveText(string text) =>
        text.Contains("Bearer ", StringComparison.OrdinalIgnoreCase) ||
        (text.AsSpan().IndexOfAny("=:/?") >= 0 && InlineSecret().IsMatch(text));

    [GeneratedRegex(@"(?:passw(?:ord|d)|pwd|secret|token|ticket|api[_-]?key|authorization|cookie)[""']?\s*[:=]|(?:https?://|/)[^\s?#]*[?#]|https?://[^\s/]*@",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex InlineSecret();

    public void Dispose() => output.Dispose();
    public ValueTask DisposeAsync() => output.DisposeAsync();
}
