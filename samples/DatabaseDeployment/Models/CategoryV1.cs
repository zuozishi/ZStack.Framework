using SqlSugar;

namespace DeploymentModels;

// 已部署的版本保留当时的实体映射。后续列变更用独立的 SQL 版本。
[SugarTable("categories")]
public sealed class CategoryV1
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "label", Length = 80)]
    public string Label { get; set; } = "";
}
