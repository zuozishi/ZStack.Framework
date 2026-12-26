#Requires -Version 7.0
# 仅在显式提供的独立空测试库中运行。不创建或清理服务端数据库。
param(
    [Parameter(Mandatory)]
    [ValidateSet('PostgreSQL', 'Kdbndp', 'SqlServer', 'MySql', 'Oracle')]
    [string]$Provider,
    [ValidateSet('net10.0', 'net11.0')]
    [string]$Framework = 'net10.0'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest

function Invoke-DeploymentCheck([int]$Expected, [string]$Operation) {
    $options = @('--config', $config, '--assembly', $model, '--connection-env', 'ZSTACK_TEST_CONNECTION', '--json')
    if ($Operation -eq 'apply' -and $partial) { $options += '--allow-non-transactional' }
    $response = & dotnet $tool $Operation @options @args 2>&1
    $code = $LASTEXITCODE
    if ($code -ne $Expected) { throw "$Provider $Operation 退出码 $code，期望 $Expected。$response" }
    return ($response | Out-String | ConvertFrom-Json)
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    try { $builder.set_ConnectionString($env:ZSTACK_TEST_CONNECTION) }
    catch { throw '请通过 ZSTACK_TEST_CONNECTION 提供临时库连接。' }
    $keys = if ($Provider -eq 'Oracle') { @('User Id') } else { @('Database', 'Initial Catalog') }
    $names = @($keys | Where-Object { $builder.ContainsKey($_) } | ForEach-Object { $builder[$_] })
    if ($names.Count -ne 1 -or $names[0] -notmatch '^zstack_test_[a-z0-9_]+$') {
        throw '仅允许名称以 zstack_test_ 开头的专用测试库。Oracle 检查用户名。'
    }

    $tool = "tools/ZStack.Database.Deploy/bin/Release/$Framework/ZStack.Database.Deploy.dll"
    $sample = 'samples/DatabaseDeployment'
    $model = "$sample/Models/bin/Release/$Framework/DeploymentModels.dll"
    $partial = $Provider -in 'MySql', 'Oracle'
    $folder = Join-Path $PWD ('artifacts/server-tests/' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($folder)
    Copy-Item -LiteralPath "$sample/categories" -Destination $folder -Recurse
    $config = Join-Path $folder 'test.json'
    $manifest = Get-Content -Raw "$sample/codefirst.json" | ConvertFrom-Json
    $manifest.DbConnection.ConnectionConfigs[0].DbType = $Provider
    $manifest.DbConnection.ConnectionConfigs[0].ConnectionString = ''
    # 保留已发布的前三个版本，追加独立的五步增量示例。
    $increment = Get-Content -Raw "$sample/incremental.json" | ConvertFrom-Json
    foreach ($entry in $increment.DatabaseDeployment.Main) {
        $entry.Version += 3
        $manifest.DatabaseDeployment.Main += $entry
    }
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $config
    $plan = Invoke-DeploymentCheck 0 plan
    if ($plan.currentVersion -ne 0 -or $plan.planMode -ne 'metadata' -or $plan.steps[0].state -ne 'listed') {
        throw '需要未部署的测试库，计划必须仅读取历史。'
    }

    # 注入主键冲突。支持事务式 DDL 的库整批回滚，非原子库必须保留未完成记录。
    $manifest.DatabaseDeployment.Main += [pscustomobject]@{ Version = 9; Script = 'conflict.sql' }
    Copy-Item -LiteralPath "$sample/categories/002_seed.sql" -Destination "$folder/conflict.sql"
    $failure = Join-Path $folder 'failure.json'
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $failure
    if (!$partial) {
        $null = Invoke-DeploymentCheck 5 apply --manifest $failure
        if ((Invoke-DeploymentCheck 0 status).currentVersion -ne 0) { throw '失败后迁移记录未回滚。' }
    }

    $first = Invoke-DeploymentCheck 0 apply --to 5
    $upgrade = Invoke-DeploymentCheck 0 apply
    $again = Invoke-DeploymentCheck 0 apply
    if ($first.currentVersion -ne 5 -or $upgrade.previousVersion -ne 5 -or $upgrade.currentVersion -ne 8 -or
        $first.steps[1].changedRows -ne 1 -or $first.steps[4].changedRows -ne 1 -or
        $upgrade.steps[5].addedColumns[0] -ne 'products.note' -or $upgrade.steps[6].changedRows -ne 2 -or
        $upgrade.steps[7].changedRows -ne 0 -or @($again.steps | Where-Object state -ne 'applied').Count -ne 0) {
        throw '实体建表、种子更新、升级或幂等检查失败。'
    }

    if ($partial) {
        $null = Invoke-DeploymentCheck 5 apply --manifest $failure
        $null = Invoke-DeploymentCheck 3 apply --manifest $failure
    }

    Write-Host "$Provider ($Framework) 实库部署验证通过。"
}
finally {
    Pop-Location
}
