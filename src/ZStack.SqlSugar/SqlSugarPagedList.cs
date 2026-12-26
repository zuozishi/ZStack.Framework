using System.Linq.Expressions;
using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>从第 1 页开始的一页数据和分页信息。</summary>
public sealed class SqlSugarPagedList<T>
{
    internal SqlSugarPagedList(int page, int pageSize, int total, IReadOnlyList<T> items)
    {
        Page = page;
        PageSize = pageSize;
        Total = total;
        Items = items;
    }

    /// <summary>请求的页码。</summary>
    public int Page { get; }
    /// <summary>每页最多返回的条数。</summary>
    public int PageSize { get; }
    /// <summary>符合查询条件的记录数。</summary>
    public int Total { get; }
    /// <summary>总页数，空集为 0。</summary>
    public int TotalPages => Total == 0 ? 0 : (Total - 1) / PageSize + 1;
    /// <summary>当前页的记录。</summary>
    public IReadOnlyList<T> Items { get; }
    /// <summary>前面是否有可用页。</summary>
    public bool HasPrevPage => Page > 1 && Total > 0;
    /// <summary>后面是否有可用页。</summary>
    public bool HasNextPage => Page < TotalPages;
}

/// <summary>SqlSugar 查询和内存序列分页。数据库分页应先指定稳定的排序。</summary>
public static class SqlSugarPagedExtensions
{
    /// <summary>同步数据库分页。</summary>
    public static SqlSugarPagedList<T> ToPagedList<T>(this ISugarQueryable<T> query, int pageIndex, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(query);
        Validate(pageIndex, pageSize);
        var total = 0;
        var items = query.ToPageList(pageIndex, pageSize, ref total);
        return new(pageIndex, pageSize, total, items);
    }

    /// <summary>在数据库端投影后同步分页。</summary>
    public static SqlSugarPagedList<TResult> ToPagedList<T, TResult>(this ISugarQueryable<T> query,
        int pageIndex, int pageSize, Expression<Func<T, TResult>> selector) =>
        query.Select(selector).ToPagedList(pageIndex, pageSize);

    /// <summary>异步数据库分页。</summary>
    public static async Task<SqlSugarPagedList<T>> ToPagedListAsync<T>(this ISugarQueryable<T> query,
        int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        Validate(pageIndex, pageSize);
        cancellationToken.ThrowIfCancellationRequested();

        var ado = query.Context.Ado;
        var previous = ado.CancellationToken;
        try
        {
            RefAsync<int> total = 0;
            var items = await query.ToPageListAsync(pageIndex, pageSize, total, cancellationToken);
            return new(pageIndex, pageSize, total.Value, items);
        }
        finally
        {
            // SqlSugar 将取消令牌写在客户端上，不能影响同一作用域的下一条命令。
            ado.CancellationToken = previous;
        }
    }

    /// <summary>在数据库端投影后异步分页。</summary>
    public static Task<SqlSugarPagedList<TResult>> ToPagedListAsync<T, TResult>(this ISugarQueryable<T> query,
        int pageIndex, int pageSize, Expression<Func<T, TResult>> selector,
        CancellationToken cancellationToken = default) =>
        query.Select(selector).ToPagedListAsync(pageIndex, pageSize, cancellationToken);

    /// <summary>内存分页，最多枚举输入序列一次。</summary>
    public static SqlSugarPagedList<T> ToPagedList<T>(this IEnumerable<T> source, int pageIndex, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(source);
        Validate(pageIndex, pageSize);
        var offset = (pageIndex - 1) * pageSize;
        if (source.TryGetNonEnumeratedCount(out var total))
        {
            return new(pageIndex, pageSize, total, source.Skip(offset).Take(pageSize).ToList());
        }

        var items = new List<T>();
        foreach (var item in source)
        {
            if (total >= offset && items.Count < pageSize)
            {
                items.Add(item);
            }

            total = checked(total + 1);
        }

        return new(pageIndex, pageSize, total, items);
    }

    private static void Validate(int pageIndex, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        if ((long)(pageIndex - 1) * pageSize > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex), "分页偏移量超过支持的范围。");
        }
    }
}
