$ErrorActionPreference = 'Stop'
$projects = [ordered]@{Launcher='launch'; Tray='tray-bin'; CameraBridge='camera'}
foreach ($item in $projects.GetEnumerator()) {
    $out = Join-Path $PSScriptRoot "../artifacts/$($item.Value)"
    $project = Join-Path $PSScriptRoot $item.Key
    dotnet publish $project -c Release -r win-arm64 --self-contained false -o $out --nologo
    if ($LASTEXITCODE -ne 0) { throw "Failed to publish $($item.Key)" }
    $binary = Get-ChildItem -LiteralPath $out -Filter '*.exe' | Select-Object -First 1
    $version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
    if (!$binary -or $binary.VersionInfo.FileVersion -ne $version) { throw 'Unexpected executable version' }
}
