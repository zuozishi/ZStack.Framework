using System.Reflection;

namespace ZStack.Extensions;

/// <summary>检查泛型层次结构和常见异步返回类型。</summary>
public static class ReflectionExtensions
{
    /// <summary>查找类型本身、基类或接口对应的开放泛型定义。传入非开放定义时按可赋值性检查。</summary>
    public static bool HasImplementedRawGeneric(this Type? type, Type generic)
    {
        ArgumentNullException.ThrowIfNull(generic);
        if (type is null)
        {
            return false;
        }
        if (!generic.IsGenericTypeDefinition)
        {
            return generic.IsAssignableFrom(type);
        }
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Matches(current))
            {
                return true;
            }
        }
        return type.GetInterfaces().Any(Matches);

        bool Matches(Type candidate) => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == generic;
    }

    /// <summary>解开一层 Task 或 ValueTask。无结果时返回 void，普通返回类型原样保留。</summary>
    public static Type GetRealReturnType(this MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var result = method.ReturnType;
        if (result == typeof(ValueTask))
        {
            return typeof(void);
        }
        if (result.IsGenericType && result.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            return result.GetGenericArguments()[0];
        }
        for (var type = result; type is not null; type = type.BaseType)
        {
            if (type == typeof(Task))
            {
                return typeof(void);
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                return type.GetGenericArguments()[0];
            }
        }
        return result;
    }
}
