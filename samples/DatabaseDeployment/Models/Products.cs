using SqlSugar;

namespace DeploymentModels;

[SugarTable("products")]
public sealed class ProductV1
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "label", Length = 80)]
    public string Label { get; set; } = "";
}

public static class ProductsV1
{
    public static IReadOnlyList<ProductV1> Rows => [new() { Id = 1, Label = "hardware" }];
}

// 发布后保留原始类型。新增可空列使用独立的版本快照。
[SugarTable("products")]
public sealed class ProductV2
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "label", Length = 80)]
    public string Label { get; set; } = "";

    [SugarColumn(ColumnName = "note", Length = 120, IsNullable = true)]
    public string? Note { get; set; }
}

public static class ProductsV2
{
    public static IReadOnlyList<ProductV2> Rows =>
    [
        // 清单只允许更新 note，第一行的 label 保留 hardware。
        new() { Id = 1, Label = "ignored", Note = "updated" },
        new() { Id = 2, Label = "software", Note = "new" }
    ];
}

public static class ProductsV3
{
    // InsertOnly 遇到重复主键会跳过整行。
    public static IReadOnlyList<ProductV2> Rows => [new() { Id = 1, Label = "ignored", Note = "ignored" }];
}
