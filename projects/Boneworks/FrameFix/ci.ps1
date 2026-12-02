param(
  [Parameter(Mandatory = $true)][ValidateSet('Build', 'Package')][string]$Action,
  [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
if ($Action -eq 'Build') {
  & dotnet build (Join-Path $PSScriptRoot 'FrameFix.csproj') -c $Configuration -p:CopyIntoGameAfterBuild=false --nologo
  if ($LASTEXITCODE -ne 0) { throw 'FrameFix build failed.' }
} else {
  if ($Configuration -ne 'Release') { throw 'FrameFix packages require Release.' }
  & (Join-Path $PSScriptRoot 'package.ps1') -SkipBuild
}
