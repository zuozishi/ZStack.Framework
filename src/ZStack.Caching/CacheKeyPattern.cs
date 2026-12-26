using System.Text;

namespace ZStack.Caching;

/// <summary>两个后端都在业务键上执行同一套通配符规则。前缀始终是字面量。</summary>
internal sealed class CacheKeyPattern
{
    private const int Star = -1;
    private const int Any = -2;
    private readonly int _namespaceLength;
    private readonly List<int> _tokens = [];

    // 第一个通配符之前的部分可直接用于缩小候选范围。没有通配符时即为完整物理键。
    public string LiteralPrefix { get; }
    public bool IsExact => _tokens.Count == 0;
    public string LiteralKey => LiteralPrefix[_namespaceLength..];

    public CacheKeyPattern(string prefix, string pattern)
    {
        _namespaceLength = prefix.Length;
        var literal = new StringBuilder(prefix);
        for (var i = 0; i < pattern.Length;)
        {
            var rune = Rune.GetRuneAt(pattern, i);
            i += rune.Utf16SequenceLength;
            if (rune.Value == '*')
            {
                if (IsExact || _tokens[^1] != Star)
                {
                    _tokens.Add(Star);
                }
            }
            else if (rune.Value == '?')
            {
                _tokens.Add(Any);
            }
            else
            {
                if (rune.Value == '\\' && i < pattern.Length && pattern[i] is '*' or '?' or '\\')
                {
                    rune = new Rune(pattern[i++]);
                }
                if (IsExact)
                {
                    literal.Append(rune);
                }
                else
                {
                    _tokens.Add(rune.Value);
                }
            }
        }
        LiteralPrefix = literal.ToString();
    }

    public string? Match(string storageKey)
    {
        if (!storageKey.StartsWith(LiteralPrefix, StringComparison.Ordinal) ||
            !MatchesSuffix(storageKey, LiteralPrefix.Length))
        {
            return null;
        }
        var key = storageKey[_namespaceLength..];
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }

    private bool MatchesSuffix(string key, int position)
    {
        // 只需记住最近的 *。失配时让它多消费一个 Unicode 标量，再重试后面的字面量。
        var next = 0;
        var star = -1;
        var retry = 0;
        while (position < key.Length)
        {
            if (next < _tokens.Count && _tokens[next] == Star)
            {
                star = next++;
                retry = position;
                if (next == _tokens.Count)
                {
                    return true;
                }
                continue;
            }
            var rune = Rune.GetRuneAt(key, position);
            if (next < _tokens.Count && (_tokens[next] == Any || _tokens[next] == rune.Value))
            {
                position += rune.Utf16SequenceLength;
                next++;
            }
            else if (star >= 0)
            {
                retry += Rune.GetRuneAt(key, retry).Utf16SequenceLength;
                position = retry;
                next = star + 1;
            }
            else
            {
                return false;
            }
        }
        return next == _tokens.Count || (next == _tokens.Count - 1 && _tokens[next] == Star);
    }
}
