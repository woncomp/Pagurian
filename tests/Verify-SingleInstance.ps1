param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [ValidateSet("x64")]
    [string]$Platform = "x64"
)

$ErrorActionPreference = "Stop"
$fixture = Join-Path $PSScriptRoot "Fixtures\SingleInstance\SingleInstance.csproj"
dotnet run --project $fixture -c $Configuration -p:Platform=$Platform
if ($LASTEXITCODE -ne 0) {
    throw "Single-instance guard regression checks failed."
}
