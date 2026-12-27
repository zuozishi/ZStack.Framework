#Requires -Version 7.0
function Get-ZStackReleaseCatalog {
    $root = Split-Path -Parent $PSScriptRoot
    $items = ([xml](Get-Content -LiteralPath "$PSScriptRoot/ReleasePackages.props" -Raw)).Project.ItemGroup
    $solution = [xml](Get-Content -LiteralPath "$root/ZStack.Framework.slnx" -Raw)
    $projects = $solution.SelectNodes('/Solution/Folder/Project').Path
    $libraries = @($items.ZStackLibrary.Include)
    $templates = @($items.ZStackTemplate.Include)
    $tools = @($items.ZStackTool.Include)
    $sets = @{ src = $libraries; templates = $templates; tools = $tools }
    foreach ($name in $sets.Keys) {
        $declared = @($projects | Where-Object { $_ -clike "$name/*.csproj" })
        if (Compare-Object -CaseSensitive $sets[$name] $declared) {
            throw "解决方案与发布清单中的 $name 项目不一致。"
        }
    }

    $version = ([xml](Get-Content -LiteralPath "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
    if ($version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-(alpha|beta|rc|preview)\.[1-9]\d*)?$') {
        throw "无效版本 $version"
    }
    $files = foreach ($path in $libraries + $templates + $tools) {
        $id = [IO.Path]::GetFileNameWithoutExtension($path)
        "$id.$version.nupkg"
        if ($path -cin $libraries) { "$id.$version.snupkg" }
    }
    [Array]::Sort($files, [StringComparer]::Ordinal)
    return @{ Version = $version; Libraries = $libraries; Templates = $templates; Tools = $tools; Files = $files }
}

function Get-ZStackReleaseChecksums([string]$Folder, [string[]]$Files) {
    $actual = @(Get-ChildItem -LiteralPath $Folder -Force)
    $diff = Compare-Object -CaseSensitive $Files @($actual | ForEach-Object Name)
    if ($diff -or ($actual | Where-Object { $_.PSIsContainer -or $_.LinkType })) {
        throw "发布文件集合与清单不符。$(@($diff | ForEach-Object InputObject) -join ', ')"
    }
    foreach ($file in $Files) {
        $hash = Get-FileHash -LiteralPath (Join-Path $Folder $file) -Algorithm SHA256
        "$($hash.Hash)  $file"
    }
}

function Assert-ZStackRelease([string]$Folder, [string]$Manifest, [string]$Tag) {
    $catalog = Get-ZStackReleaseCatalog
    if ($Tag -cne "v$($catalog.Version)") { throw '发布标签与仓库版本不符。' }
    $actual = Get-ZStackReleaseChecksums $Folder $catalog.Files
    $expected = Get-Content -LiteralPath $Manifest
    if (($actual -join "`n") -cne ($expected -join "`n")) {
        throw '发布文件与验收时的 SHA256 清单不一致。'
    }
}
