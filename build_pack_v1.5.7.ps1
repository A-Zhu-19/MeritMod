# MeritMod Fork single-target packaging for Bannerlord v1.5.7 (other game targets intentionally not built).
param(
    [string]$DotNet = 'dotnet',
    [string]$TargetFrameworkRootPath = '',
    [string]$RefDllDir = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# Standard ZIP writer: always use forward-slash entry names (Windows PowerShell 5.1
# Compress-Archive writes backslashes, which breaks extraction in non-Windows/zip tools).
function New-PortableZip {
    param([string]$SourceDir, [string]$ZipPath, [string]$RootName)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    $parent = [IO.Path]::GetDirectoryName($ZipPath)
    if (-not [IO.Directory]::Exists($parent)) { [IO.Directory]::CreateDirectory($parent) | Out-Null }
    $base = [IO.Path]::GetFullPath($SourceDir).TrimEnd('\', '/')
    $fs = [IO.File]::Open($ZipPath, [IO.FileMode]::CreateNew)
    try {
        $zip = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            $zip.CreateEntry("$RootName/") | Out-Null
            foreach ($d in [IO.Directory]::GetDirectories($base, '*', [IO.SearchOption]::AllDirectories)) {
                $rel = $d.Substring($base.Length + 1).Replace('\', '/')
                $zip.CreateEntry("$RootName/$rel/") | Out-Null
            }
            foreach ($f in [IO.Directory]::GetFiles($base, '*', [IO.SearchOption]::AllDirectories)) {
                $rel = $f.Substring($base.Length + 1).Replace('\', '/')
                $e = $zip.CreateEntry("$RootName/$rel", [IO.Compression.CompressionLevel]::Optimal)
                $e.LastWriteTime = [DateTimeOffset][IO.File]::GetLastWriteTime($f)
                $out = $e.Open()
                try {
                    $in = [IO.File]::OpenRead($f)
                    try { $in.CopyTo($out) } finally { $in.Dispose() }
                } finally { $out.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $fs.Dispose() }
}

$gameVersion = 'v1.5.7'
$proj = Join-Path $root "Projects\MeritMod_$gameVersion.csproj"

# 分支版本单一权威：SubModule.xml 的 <Version>；打包前校验源码常量和 README 当前版本行。
$modXmlPath = Join-Path $root 'Packaging\SubModule.xml'
$modXml = [xml]([IO.File]::ReadAllText($modXmlPath, [Text.Encoding]::UTF8))
$modTag = [string]$modXml.Module.Version.value
$modName = [string]$modXml.Module.Name.value
$modId = [string]$modXml.Module.Id.value
if ($modId -ne 'MeritMod') { throw "Fork must keep technical module Id=MeritMod (found '$modId')" }
if ($modName -ne 'MeritMod Fork') { throw "SubModule.xml Name must be 'MeritMod Fork' (found '$modName')" }
$sourceText = [IO.File]::ReadAllText((Join-Path $root 'Source\MeritModSubModule.cs'), [Text.Encoding]::UTF8)
$sourceVer = [regex]::Match($sourceText, 'public const string ModVersion = "([^"]+)"')
if (-not $sourceVer.Success -or $sourceVer.Groups[1].Value -ne $modTag.TrimStart('v')) {
    throw "Version mismatch: SubModule.xml=$modTag, MeritModSubModule.ModVersion=$(if ($sourceVer.Success) { $sourceVer.Groups[1].Value } else { '<missing>' })"
}
$readmeText = [IO.File]::ReadAllText((Join-Path $root 'README.md'), [Text.Encoding]::UTF8)
if ($readmeText -notmatch [regex]::Escape("| 当前版本 | $modTag |")) {
    throw "README.md current version row must match SubModule.xml: | 当前版本 | $modTag |"
}

Write-Host "=== [1/4] Build MeritMod Fork $modTag ($gameVersion, Release/x64) ===" -ForegroundColor Cyan
$msbuildArgs = @('msbuild', $proj, '/t:Rebuild', '/p:Configuration=Release', '/p:Platform=x64', '/v:minimal', '/nologo')
if ($TargetFrameworkRootPath) { $msbuildArgs += "/p:TargetFrameworkRootPath=$TargetFrameworkRootPath" }
if ($RefDllDir) { $msbuildArgs += "/p:RefDllDir=$RefDllDir" }
& $DotNet @msbuildArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed: $gameVersion" }

$builtDll = Join-Path $root "BuildOutput\ReleasePack\bin\Win64_Shipping_Client\MeritMod.$gameVersion.dll"
if (-not (Test-Path -LiteralPath $builtDll)) { throw "Built DLL not found: $builtDll" }

Write-Host "=== [2/4] Prepare package directory ===" -ForegroundColor Cyan
$packBase = Join-Path $root 'BuildOutput\MeritModFork_Pack'
$packRoot = Join-Path $packBase 'MeritMod'
$binOut = Join-Path $packRoot 'bin\Win64_Shipping_Client'
if (Test-Path -LiteralPath $packBase) { Remove-Item -LiteralPath $packBase -Recurse -Force }
New-Item -ItemType Directory -Force -Path $binOut | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'Packaging\SubModule.xml') -Destination (Join-Path $packRoot 'SubModule.xml') -Force
# 分发内含许可/署名/玩家差异文档，便于玩家在本地直接查看。
foreach ($doc in @('LICENSE', 'NOTICE.md', 'README.md', 'CHANGELOG.md', '玩家版功能区别.md')) {
    $docSrc = Join-Path $root $doc
    if (-not (Test-Path -LiteralPath $docSrc)) { throw "Missing attribution/player document: $doc" }
    Copy-Item -LiteralPath $docSrc -Destination (Join-Path $packRoot $doc) -Force
}
Copy-Item -LiteralPath (Join-Path $root 'LoaderLib\Bannerlord.ModuleLoader.MeritMod.dll') -Destination $binOut -Force
Copy-Item -LiteralPath $builtDll -Destination (Join-Path $binOut "MeritMod.$gameVersion.dll") -Force
foreach ($d in @('GUI', 'ModuleData')) {
    $src = Join-Path $root "Packaging\$d"
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $packRoot $d) -Recurse -Force }
}

Write-Host "=== [3/4] Collect all v1.4 panel mothers ===" -ForegroundColor Cyan
$panelTpl = Join-Path $root 'PrefabTemplates\Panels'
$panelDst = Join-Path $packRoot 'GUI\Prefabs'
New-Item -ItemType Directory -Force -Path $panelDst | Out-Null
$panelMasters = @(Get-ChildItem -LiteralPath $panelTpl -Filter '*.v1.4.xml' -File)
if ($panelMasters.Count -eq 0) { throw 'No v1.4 panel masters found' }
foreach ($tf in $panelMasters) {
    $pn = $tf.Name -replace '\.v1\.4\.xml$', ''
    Copy-Item -LiteralPath $tf.FullName -Destination (Join-Path $panelDst ($pn + '.xml')) -Force
}
$requiredPanels = @('MeritPanel', 'SquireRecruitPrefPanel', 'SquireCommandPanel', 'MeritHubPanel', 'SquireArchivePanel', 'MeritCombatRolePanel', 'SquirePickerPanel', 'MeritIndustryPanel', 'TerritoryPanel', 'TavernPanel', 'HeroMeritPanel', 'MarriageCandidatePanel', 'BatchPromotePanel', 'UnifiedTitlePanel', 'FormationTodoPanel')
foreach ($pn in $requiredPanels) {
    $target = Join-Path $panelDst ($pn + '.xml')
    if (-not (Test-Path -LiteralPath $target)) { throw "Package is missing required panel: $pn" }
}
if (-not (Test-Path -LiteralPath (Join-Path $panelDst 'EquipmentSelectPanel.xml'))) { throw 'Package is missing EquipmentSelectPanel.xml' }
Write-Host "  copied $($panelMasters.Count) v1.4 panel templates"

Write-Host "=== [4/4] Versioned ZIP ===" -ForegroundColor Cyan
$zipPath = Join-Path $root "BuildOutput\MeritModFork_${modTag}_Bannerlord1.5.7.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
New-PortableZip -SourceDir $packRoot -ZipPath $zipPath -RootName 'MeritMod'
if (-not (Test-Path -LiteralPath $zipPath)) { throw 'ZIP was not created' }

# Verify the zip contains the DLL, loader, SubModule and all modified panels.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $names = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' })
    $badSeparators = @($zip.Entries | Where-Object { $_.FullName.Contains('\') })
    if ($badSeparators.Count -gt 0) { throw "ZIP contains backslash entry names (not standard): $($badSeparators[0].FullName)" }
    if ($names -notcontains 'MeritMod/SubModule.xml') { throw 'ZIP layout is wrong: expected MeritMod/SubModule.xml at archive root' }
    foreach ($need in @('MeritMod/SubModule.xml', 'MeritMod/bin/Win64_Shipping_Client/MeritMod.v1.5.7.dll', 'MeritMod/bin/Win64_Shipping_Client/Bannerlord.ModuleLoader.MeritMod.dll', 'MeritMod/GUI/Prefabs/SquireRecruitPrefPanel.xml', 'MeritMod/GUI/Prefabs/SquireCommandPanel.xml', 'MeritMod/GUI/Prefabs/MeritPanel.xml', 'MeritMod/LICENSE', 'MeritMod/NOTICE.md', 'MeritMod/README.md', 'MeritMod/CHANGELOG.md', 'MeritMod/玩家版功能区别.md')) {
        if ($names -notcontains $need) { throw "ZIP verification failed; missing $need" }
    }
    Write-Host "  zip entries: $($names.Count)"
} finally { $zip.Dispose() }
Write-Host "PACK OK: $packRoot" -ForegroundColor Green
Write-Host "ZIP OK: $zipPath" -ForegroundColor Green

# 只保留本次最新包：必须在 ZIP 创建并验证通过后执行，避免本次失败反而删掉上一版。
$outDir = Join-Path $root 'BuildOutput'
if (Test-Path -LiteralPath $outDir) {
    $keepFull = [IO.Path]::GetFullPath($zipPath)
    $oldPackages = @(Get-ChildItem -LiteralPath $outDir -File -Filter 'MeritMod*.zip' | Where-Object { [IO.Path]::GetFullPath($_.FullName) -ne $keepFull })
    foreach ($old in $oldPackages) {
        try {
            Remove-Item -LiteralPath $old.FullName -Force
            Write-Host "  removed old package: $($old.Name)" -ForegroundColor DarkGray
        } catch {
            Write-Warning "旧包未删除（可能被占用）：$($old.Name)：$($_.Exception.Message)"
        }
    }
}
