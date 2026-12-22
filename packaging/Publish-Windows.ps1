param([string]$Version = "")

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\QuickMacro.WinUI\QuickMacro.WinUI.csproj'
$output = Join-Path $root 'artifacts\publish\win-x64'
$publishArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:Platform=x64', '-o', $output)
if ($Version) {
    $publishArgs += @("-p:Version=$Version", "-p:InformationalVersion=$Version")
}
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
Write-Host "Self-contained x64 publish created at $output"
