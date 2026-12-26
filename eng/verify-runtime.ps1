#Requires -Version 7.0
# 显式联调入口。每个目标框架使用独立的主库与租户库，不复用已存在的表。
param(
    [Parameter(Mandatory)]
    [ValidateSet('PostgreSQL', 'SqlServer', 'MySql', 'Oracle')]
    [string]$Provider,
    [ValidateSet('net10.0', 'net11.0')]
    [string]$Framework = 'net10.0',
    [switch]$WithDeployment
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

    $env:ZSTACK_RUNTIME_PROVIDER = $Provider
    $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT = '0'
    if ($WithDeployment) {
        $env:ZSTACK_TEST_CONNECTION = $env:ZSTACK_RUNTIME_MAIN
        & "$PSScriptRoot/verify-server.ps1" -Provider $Provider -Framework $Framework
        $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT = '1'
    }

    $results = Join-Path $PWD ('artifacts/server-tests/' + [guid]::NewGuid().ToString('N'))
    $file = "Runtime.$Provider.$Framework.trx"
    & dotnet test tests/ZStack.SqlSugar.IntegrationTests -c Release -f $Framework --no-build --no-restore `
        --results-directory $results --logger "trx;LogFileName=$file"
    if ($LASTEXITCODE -ne 0) { throw "$Provider ($Framework) 数据访问联调失败。" }
    $report = [xml](Get-Content -Raw -LiteralPath (Join-Path $results $file))
    $counts = $report.TestRun.ResultSummary.Counters
    if ([int]$counts.executed -lt 1 -or [int]$counts.passed -ne [int]$counts.total) {
        throw '存在未执行或未通过的运行时测试。'
    }
    Write-Host "$Provider ($Framework) 运行时 $($counts.passed) 项测试已通过。"
}
finally {
    $env:ZSTACK_TEST_CONNECTION = $oldSource
    $env:ZSTACK_RUNTIME_PROVIDER = $oldEngine
    $env:ZSTACK_RUNTIME_CHECK_DEPLOYMENT = $oldCheck
    Pop-Location
}
