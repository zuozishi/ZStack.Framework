using ZStack.Extensions;

var before = new Profile { Id = 7, Status = 0, Tags = ["sales"] };
var after = new Profile { Id = 99, Status = 1, Tags = ["sales"] };

// 先预览。独立数组的内容相同，标识不允许由输入覆盖。
var preview = before.Diff(after);
var status = preview.Items.Single();
if (status.Property.Name != nameof(Profile.Status) || status.OriginValue != "停用" ||
    status.CurrentValue != "启用" || before.Status != 0)
{
    throw new InvalidOperationException("差异预览与预期不符。");
}
Console.WriteLine($"{status.Property.Name} | {status.OriginValue} → {status.CurrentValue}");

before.Diff(after, updateValue: true);
if (before.Id != 7 || before.Status != 1 || before.Diff(after).HasChange)
{
    throw new InvalidOperationException("更新后的属性与预期不符。");
}

var query = new Dictionary<string, string> { ["q"] = "a b" }.ToQueryString();
Console.WriteLine($"ExtensionsDemo | id={before.Id} status={before.Status} {query} size={1536L.GetFriendlySize()}");

[Updateable]
internal sealed class Profile
{
    [Updateable(IsIgnore = true)]
    public int Id { get; set; }

    [ValueMapping(0, "停用"), ValueMapping(1, "启用")]
    public int Status { get; set; }

    [Updateable(IsJson = true)]
    public string[] Tags { get; set; } = [];
}
