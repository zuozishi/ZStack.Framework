#Requires -Version 7.0
param([Parameter(Mandatory)][string]$Workspace)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/release-packages.ps1"

$catalog = Get-ZStackReleaseCatalog
$version = $catalog.Version
$library = "ZStack.DependencyInjection.$version"
$template = "ZStack.Framework.Templates.WebApi.$version.nupkg"
$tool = "ZStack.Database.Deploy.$version.nupkg"
$manifest = Join-Path $Workspace 'SHA256SUMS'

function New-Fixture([string]$Name, [string[]]$Skip = @()) {
    $folder = (New-Item -ItemType Directory -Path (Join-Path $Workspace $Name)).FullName
    foreach ($file in $catalog.Files) {
        if ($file -cnotin $Skip) {
            [IO.File]::WriteAllText((Join-Path $folder $file), 'fixture')
        }
    }
    return $folder
}

function Assert-Rejected($Folder, $Expected, $Tag = "v$version") {
    try { Assert-ZStackRelease -Folder $Folder -Manifest $manifest -Tag $Tag }
    catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        return
    }
    throw "错误地接受了 $Folder ($Tag)"
}

$full = New-Fixture 'complete'
Get-ZStackReleaseChecksums $full $catalog.Files | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
Assert-ZStackRelease $full $manifest "v$version"
Assert-Rejected (New-Fixture 'missing-symbol' "$library.snupkg") '文件集合'
Assert-Rejected (New-Fixture 'missing-pair' @("$library.nupkg", "$library.snupkg")) '文件集合'
Assert-Rejected (New-Fixture 'missing-template' $template) '文件集合'
Assert-Rejected (New-Fixture 'missing-tool' $tool) '文件集合'
$extra = New-Fixture 'extra'
[IO.File]::WriteAllText((Join-Path $extra 'unlisted.nupkg'), 'fixture')
Assert-Rejected $extra '文件集合'
$wrong = New-Fixture 'wrong-version' $template
[IO.File]::WriteAllText((Join-Path $wrong "ZStack.Framework.Templates.WebApi.$version.other.nupkg"), 'fixture')
Assert-Rejected $wrong '文件集合'
Assert-Rejected $full '标签' "v$version.other"
$modified = New-Fixture 'modified'
[IO.File]::WriteAllText((Join-Path $modified "$library.snupkg"), 'changed')
Assert-Rejected $modified 'SHA256'
Add-Content -LiteralPath $manifest -Value 'invalid'
Assert-Rejected $full 'SHA256'
Write-Host '发布核验回归通过，完整集合放行，9 种错误均已拦截。'
