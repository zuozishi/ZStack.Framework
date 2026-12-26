namespace ZStack.Database.Deploy;

internal sealed record Step(long Version, string Script, string[] Shards, string Checksum,
    string State, string? AppliedUtc, long? ChangedRows);

internal sealed record DeploymentReport(string Command, string Source, bool Created, bool RequiresCreation,
    long PreviousVersion, long CurrentVersion, long TargetVersion, IReadOnlyList<Step> Steps)
{
    public void Print(TextWriter output)
    {
        output.WriteLine($"{Command}  {Source}  当前版本 {CurrentVersion}  目标版本 {TargetVersion}");
        if (RequiresCreation)
        {
            output.WriteLine("目标库尚不存在，首次部署需使用 apply --create。");
        }
        else if (Created)
        {
            output.WriteLine("已新建目标库。");
        }

        foreach (var step in Steps)
        {
            var detail = step.Shards.Length > 0 ? $"  分表 {string.Join(", ", step.Shards)}" : "";
            if (step.ChangedRows is not null)
            {
                detail += $"  数据变更 {step.ChangedRows} 行";
            }

            output.WriteLine($"  {step.Version}  {step.State,-9}  {step.Script}{detail}  {step.AppliedUtc}".TrimEnd());
        }
    }
}
