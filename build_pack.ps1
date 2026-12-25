# MeritMod 多版本一键打包（官方 Bannerlord.ModuleLoader）
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $MyInvocation.MyCommand.Path

# 标准 ZIP 写入：条目名统一用正斜杠（Windows PowerShell 5.1 的 Compress-Archive 会写反斜杠，跨平台/标准解压工具会当成文件名）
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

$projDir=Join-Path $root 'Projects'
$versions=@('v1.3.15','v1.4.5','v1.4.6','v1.4.7','v1.4.8','v1.5.7')
$resDirs=@('GUI','ModuleData')
Write-Host '=== [1/4] Release 编译全部实现工程 ===' -ForegroundColor Cyan
foreach($v in $versions){
  Write-Host "  -> $v"
  dotnet build (Join-Path $projDir "MeritMod_$v.csproj") --configuration Release -v q | Out-Null
  if($LASTEXITCODE -ne 0){ throw "编译失败: $v" }
}
Write-Host '=== [2/4] 准备发布目录 ===' -ForegroundColor Cyan
$packRoot=Join-Path $root "BuildOutput\MeritMod_Pack\MeritMod"
$binOut=Join-Path $packRoot 'bin\Win64_Shipping_Client'
$packBase=Join-Path $root "BuildOutput\MeritMod_Pack"
if(Test-Path $packBase){ Remove-Item $packBase -Recurse -Force }
New-Item -ItemType Directory -Force -Path $binOut|Out-Null
Write-Host '=== [3/4] 汇集 ===' -ForegroundColor Cyan
Copy-Item (Join-Path $root 'Packaging\SubModule.xml') (Join-Path $packRoot 'SubModule.xml') -Force
Copy-Item (Join-Path $root 'LoaderLib\Bannerlord.ModuleLoader.MeritMod.dll') $binOut -Force
$built=Join-Path $root 'BuildOutput\ReleasePack\bin\Win64_Shipping_Client'
foreach($v in $versions){
  $f=Join-Path $built "MeritMod.$v.dll"; if(Test-Path $f){ Copy-Item $f $binOut -Force }
}
foreach($d in $resDirs){ $s=Join-Path $root "Packaging\$d"; if(Test-Path $s){ Copy-Item $s (Join-Path $packRoot $d) -Recurse -Force } }
# 自建面板唯一真源是 PrefabTemplates 双母本；发布包统一用 v1.4 母本覆盖，避免 Packaging 残留旧面板
$panelTpl=Join-Path $root 'PrefabTemplates\Panels'
$panelDst=Join-Path $packRoot 'GUI\Prefabs'
New-Item -ItemType Directory -Force -Path $panelDst | Out-Null
$panelMasters=@(Get-ChildItem -LiteralPath $panelTpl -Filter '*.v1.4.xml' -File)
if($panelMasters.Count -eq 0){ throw 'PrefabTemplates\Panels 下未找到任何 v1.4 面板母本' }
foreach($tf in $panelMasters){
  $pn=$tf.Name -replace '\.v1\.4\.xml$',''
  $target=Join-Path $panelDst ($pn+'.xml')
  Copy-Item -LiteralPath $tf.FullName -Destination $target -Force
  if(-not (Test-Path -LiteralPath $target)){ throw "发布清单缺少必需面板: $pn" }
}
$requiredPanels=@('MeritPanel','SquireRecruitPrefPanel','SquireCommandPanel','MeritHubPanel','SquireArchivePanel','MeritCombatRolePanel','FormationTodoPanel')
foreach($pn in $requiredPanels){
  if(-not (Test-Path -LiteralPath (Join-Path $panelDst ($pn+'.xml')))){ throw "发布清单缺少必需面板: $pn" }
}
Write-Host '=== [4/4] GameVersion 校验（可选） ===' -ForegroundColor Cyan
$ilspy = Get-Command ilspycmd -ErrorAction SilentlyContinue
if(-not $ilspy){
  Write-Host '  未找到 ilspycmd（.NET 全局工具），跳过 GameVersion 反读校验。需要时: dotnet tool install --global ilspycmd' -ForegroundColor Yellow
} else {
  Get-ChildItem $binOut -Filter '*.dll'|Sort-Object Name|ForEach-Object{
    $gv=ilspycmd $_.FullName 2>$null|Select-String -Pattern 'AssemblyMetadata\("GameVersion", "([^"]+)"\)'|Select-Object -First 1
    $tag=if($gv){$gv.Matches[0].Groups[1].Value}else{'(loader/无GameVersion)'}
    '  {0,-34} {1,7}KB  {2}' -f $_.Name,[math]::Round($_.Length/1kb,1),$tag
  }
}
Write-Host "
打包完成: $packRoot" -ForegroundColor Green

# 版本化 ZIP：文件名取 Packaging\SubModule.xml 的 Mod 版本 + 目标游戏版本标签
$modXml=[xml]([IO.File]::ReadAllText((Join-Path $root 'Packaging\SubModule.xml'),[Text.Encoding]::UTF8))
$modTag=[string]$modXml.Module.Version.value
$buildTag=if($versions.Count -eq 6){'AllVersions'}else{($versions -join '_')}
$zipPath=Join-Path $root ("BuildOutput\MeritMod_${modTag}_${buildTag}.zip")
if(Test-Path -LiteralPath $zipPath){ Remove-Item -LiteralPath $zipPath -Force }
New-PortableZip -SourceDir $packRoot -ZipPath $zipPath -RootName 'MeritMod'
Write-Host "ZIP: $zipPath" -ForegroundColor Green

# 只保留本次最新包：BuildOutput 下旧 MeritMod_*.zip 在本包创建成功后清理。
$outDir=Join-Path $root 'BuildOutput'
if(Test-Path -LiteralPath $outDir){
  $keepFull=[IO.Path]::GetFullPath($zipPath)
  $oldPackages=@(Get-ChildItem -LiteralPath $outDir -File -Filter 'MeritMod_*.zip' | Where-Object { [IO.Path]::GetFullPath($_.FullName) -ne $keepFull })
  foreach($old in $oldPackages){
    try{
      Remove-Item -LiteralPath $old.FullName -Force
      Write-Host "  removed old package: $($old.Name)" -ForegroundColor DarkGray
    }catch{
      Write-Warning "旧包未删除（可能被占用）：$($old.Name)：$($_.Exception.Message)"
    }
  }
}
