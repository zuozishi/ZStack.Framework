namespace ZStack.Database.Deploy;

internal sealed record Step(long Version, string Script, string[] Shards, string Checksum,
    string State, string? AppliedUtc, long? ChangedRows, string[] Tables, string[] AddedColumns, string? SeedMode);

internal sealed record DeploymentReport(string Command, string Source, bool Created, bool RequiresCreation,
    long PreviousVersion, long CurrentVersion, long TargetVersion, IReadOnlyList<Step> Steps, string Provider, string PlanMode, string TransactionMode)
{
    public void Print(TextWriter output)
    {
        output.WriteLine($"{Command}  {Source}  {Provider}  当前版本 {CurrentVersion}  目标版本 {TargetVersion}");
        if (Command == "plan" && PlanMode == "metadata")
        {
            output.WriteLine("只读核对迁移历史，未执行 SQL 或实体建表。");
        }
        if (TransactionMode == "nonAtomic")
        {
            output.WriteLine("该数据源的结构变更可能单独提交，失败后需核对实际状态。");
        }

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
            if (step.Tables.Length > 0)
            {
                var action = step.Script switch
                {
                    "AddColumns" => $"新增列 {string.Join(", ", step.AddedColumns)}",
                    "Seed" => $"种子 {step.SeedMode} {string.Join(", ", step.Tables)}",
                    _ => $"新建表 {string.Join(", ", step.Tables)}"
                };
                detail += $"  {action}";
            }
            if (step.ChangedRows is not null)
            {
                detail += $"  数据变更 {step.ChangedRows} 行";
            }

            output.WriteLine($"  {step.Version}  {step.State,-9}  {step.Script}{detail}  {step.AppliedUtc}".TrimEnd());
        }
    }
}
