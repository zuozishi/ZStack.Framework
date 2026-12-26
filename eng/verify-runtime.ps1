#Requires -Version 7.0
# 显式联调入口。每个目标框架使用独立的主库与租户库，不复用已存在的表。
param(
    [Parameter(Mandatory)]
    [ValidateSet('PostgreSQL', 'Kdbndp', 'SqlServer', 'MySql', 'Oracle')]
    [string]$Provider,
    [ValidateSet('net10.0', 'net11.0')]
    [string]$Framework = 'net10.0',
    [switch]$WithDeployment,
    [ValidateSet('pg', 'oracle', 'sqlserver')]
    [string]$KingbaseMode
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path -Parent $PSScriptRoot)
$oldSource = $env:ZSTACK_TEST_CONNECTION
$oldEngine = $env:ZSTACK_RUNTIME_PROVIDER
$oldCheck = $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT
try {
    $names = foreach ($value in @($env:ZSTACK_RUNTIME_MAIN, $env:ZSTACK_RUNTIME_SALES)) {
        $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
        try { $builder.set_ConnectionString($value) }
        catch { throw '请提供两条有效的专用测试库连接。' }
        $keys = if ($Provider -eq 'Oracle') { @('User Id') } else { @('Database', 'Initial Catalog') }
        $selected = @($keys | Where-Object { $builder.ContainsKey($_) } | ForEach-Object { $builder[$_] })
        if ($selected.Count -ne 1 -or $selected[0] -notmatch '^zstack_test_[a-z0-9_]+$') {
            throw '请通过 ZSTACK_RUNTIME_MAIN 和 ZSTACK_RUNTIME_SALES 指定 zstack_test_ 前缀的库或 Oracle 用户。'
        }
        $selected[0]
    }
    if ($names[0] -eq $names[1]) { throw '主库、租户库需分别提供独立测试库。' }

    if ($KingbaseMode -and $Provider -ne 'Kdbndp') { throw '-KingbaseMode 仅适用于 Kdbndp。' }
    $label = $Provider
    if ($Provider -eq 'Kdbndp') {
        # 在部署或建表前，按服务器返回值核对两条连接，避免把其他兼容模式计入本次结果。
        $driver = Resolve-Path "tests/ZStack.SqlSugar.IntegrationTests/bin/Release/$Framework/Kdbndp.dll"
        [void][Reflection.Assembly]::LoadFrom($driver.Path)
        foreach ($source in 'MAIN', 'SALES') {
            try {
                $settings = [Kdbndp.KdbndpConnectionStringBuilder]::new(
                    [Environment]::GetEnvironmentVariable("ZSTACK_RUNTIME_$source"))
                $settings.Pooling = $false
                $db = [Kdbndp.KdbndpConnection]::new($settings.ConnectionString)
                try {
                    $db.Open()
                    $query = $db.CreateCommand()
                    try {
                        $query.CommandText = 'SHOW database_mode'
                        $actual = $query.ExecuteScalar()
                    }
                    finally { $query.Dispose() }
                }
                finally { $db.Dispose() }
            }
            catch { throw "无法核对金仓 $source 测试库的兼容模式。" }
            if ($actual -notin 'pg', 'oracle', 'sqlserver' -or ($KingbaseMode -and $actual -ne $KingbaseMode)) {
                throw "金仓 $source 测试库的兼容模式未受支持或与预期不符。"
            }
            $KingbaseMode = $actual
        }
        $label = "$Provider.$KingbaseMode"
        Write-Host "KingbaseES ($KingbaseMode) 主库和租户库兼容模式已确认。"
    }

    $env:ZSTACK_RUNTIME_PROVIDER = $Provider
    $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT = '0'
    if ($WithDeployment) {
        $env:ZSTACK_TEST_CONNECTION = $env:ZSTACK_RUNTIME_MAIN
        & "$PSScriptRoot/verify-server.ps1" -Provider $Provider -Framework $Framework
        $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT = '1'
    }

    $results = Join-Path $PWD ('artifacts/server-tests/' + [guid]::NewGuid().ToString('N'))
    $file = "Runtime.$label.$Framework.trx"
    & dotnet test tests/ZStack.SqlSugar.IntegrationTests -c Release -f $Framework --no-build --no-restore `
        --results-directory $results --logger "trx;LogFileName=$file"
    if ($LASTEXITCODE -ne 0) { throw "$Provider ($Framework) 数据访问联调失败。" }
    $report = [xml](Get-Content -Raw -LiteralPath (Join-Path $results $file))
    $counts = $report.TestRun.ResultSummary.Counters
    if ([int]$counts.executed -lt 1 -or [int]$counts.passed -ne [int]$counts.total) {
        throw '存在未执行或未通过的运行时测试。'
    }
    Write-Host "$label ($Framework) 运行时 $($counts.passed) 项测试已通过。"
}
finally {
    $env:ZSTACK_TEST_CONNECTION = $oldSource
    $env:ZSTACK_RUNTIME_PROVIDER = $oldEngine
    $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT = $oldCheck
    Pop-Location
}
