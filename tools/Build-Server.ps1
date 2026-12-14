param(
    [string]$TorchRoot = $env:TorchRoot,
    [string]$GameBin = $env:GameBin
)

$ErrorActionPreference = 'Stop'
if (-not $TorchRoot) { throw 'Set TorchRoot or pass -TorchRoot.' }
$TorchRoot = (Resolve-Path -LiteralPath $TorchRoot).Path
if (-not $GameBin) { $GameBin = Join-Path $TorchRoot 'DedicatedServer64' }
$GameBin = (Resolve-Path -LiteralPath $GameBin).Path
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'dist'
$build = Join-Path $output 'build'
$server = Join-Path $build 'bin/EnhancedResearch.Torch/release'
$probe = Join-Path $build 'bin/CombinedResearchProbe/release/CombinedResearchProbe.exe'
foreach ($project in 'src/EnhancedResearch.Torch', 'tools/CombinedResearchProbe') {
    dotnet build (Join-Path $root $project) -c Release --artifacts-path $build "-p:TorchRoot=$TorchRoot" "-p:GameBin=$GameBin" --nologo
    if ($LASTEXITCODE) { throw "Build failed: $project" }
}

$manifest = [xml](Get-Content -LiteralPath (Join-Path $server 'manifest.xml') -Raw)
$version = $manifest.PluginManifest.Version
$assembly = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $server 'EnhancedResearch.Torch.dll'))
if ($assembly.Version.ToString(3) -ne $version) { throw 'Assembly and manifest version mismatch.' }
$filename = "EnhancedResearch-Torch-$version.zip"
$zip = Join-Path $output $filename
$files = @('EnhancedResearch.Torch.dll', 'EnhancedResearch.Core.dll', 'manifest.xml') |
    ForEach-Object { Join-Path $server $_ }
$files += Join-Path $root 'LICENSE'
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force

$verify = Join-Path $output ([Guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath $zip -DestinationPath $verify
& $probe $TorchRoot $verify $GameBin
if ($LASTEXITCODE) { throw 'Plugin checks failed.' }
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$digest  $filename" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Output "Verified $filename ($digest)"
