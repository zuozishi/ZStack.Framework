using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ZStack.Options;

internal sealed class SectionSetup<TOptions>(string name, string path) :
#if NET11_0_OR_GREATER
    IAsyncValidateOptions<TOptions>
#else
    IValidateOptions<TOptions>
#endif
    where TOptions : class
{
    private readonly DataAnnotationValidateOptions<TOptions> _annotations = new(name);

    public string Name { get; } = name;
    public string Path { get; } = path;

    public void Bind(TOptions options, IConfiguration configuration)
    {
        try
        {
            var section = configuration.GetSection(Path);
            if (section.Value is null)
            {
                section.Bind(options, settings => settings.ErrorOnUnknownConfiguration = true);
                return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 绑定器的内部异常可能包含原值。只按已知的公开属性定位，不转发异常文本。
            var field = Properties().FirstOrDefault(property =>
                exception.Message.Contains($"'{Path}:{property.Name}'", StringComparison.OrdinalIgnoreCase) ||
                exception.Message.Contains($"'{Path}:{property.Name}:", StringComparison.OrdinalIgnoreCase));
            var location = field is null ? Path : $"{Path}:{field.Name}";
            throw new OptionsValidationException(Name, typeof(TOptions),
                [$"{location} 绑定失败，请检查未知字段和配置值类型。"]);
        }
        throw new OptionsValidationException(Name, typeof(TOptions), [$"{Path} 应为对象配置节。"]);
    }

    public ValidateOptionsResult Validate(string? name, TOptions options)
    {
        try
        {
            return Redact(_annotations.Validate(name, options));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ValidateOptionsResult.Fail($"{Path} 数据注解校验发生异常。");
        }
    }

#if NET11_0_OR_GREATER
    public async Task<ValidateOptionsResult> ValidateAsync(
        string? name, TOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return Redact(await _annotations.ValidateAsync(name, options, cancellationToken));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValidateOptionsResult.Fail($"{Path} 数据注解校验发生异常。");
        }
    }
#endif

    private ValidateOptionsResult Redact(ValidateOptionsResult result)
    {
        if (!result.Failed)
        {
            return result;
        }

        // 自定义注解、IValidatableObject 的消息和成员名均可能含有原值。
        // 平台只提供格式化后的文本，无法匹配到模型属性时仅报告配置节。
        var failures = Properties()
            .Where(property => result.FailureMessage.Contains($"'{property.Name}'", StringComparison.Ordinal) ||
                result.FailureMessage.Contains($".{property.Name}'", StringComparison.Ordinal) ||
                result.FailureMessage.Contains($".{property.Name}[", StringComparison.Ordinal))
            .Select(property => $"{Path}:{property.Name} 数据注解校验失败。");
        // 立即物化，避免返回的迭代器通过闭包保留原始校验消息。
        return ValidateOptionsResult.Fail(failures.DefaultIfEmpty($"{Path} 数据注解校验失败。").ToArray());
    }

    private static PropertyInfo[] Properties() =>
        typeof(TOptions).GetProperties(BindingFlags.Instance | BindingFlags.Public);
}
