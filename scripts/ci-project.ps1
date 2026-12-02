param(
  [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9_-]+$')][string]$Game,
  [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9_-]+$')][string]$Project,
  [ValidateSet('Build', 'Package')][string]$Action = 'Build',
  [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
  [string]$RepositoryRoot
)
$ErrorActionPreference = 'Stop'
if (!$RepositoryRoot) { $RepositoryRoot = Split-Path -Parent $PSScriptRoot }
$root = (Resolve-Path -LiteralPath $RepositoryRoot).Path
$projectDirectory = Join-Path $root "projects/$Game/$Project"
if (!(Test-Path -LiteralPath $projectDirectory -PathType Container)) { throw "Project not found: $Game/$Project" }
if ($Action -eq 'Package' -and $Configuration -ne 'Release') { throw 'Only Release builds can be packaged.' }

Push-Location $root
try {
  # A project hook owns both actions. Build errors never fall through to the default.
  $hook = Join-Path $projectDirectory 'ci.ps1'
  if (Test-Path -LiteralPath $hook -PathType Leaf) {
    $LASTEXITCODE = 0
    & $hook -Action $Action -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Custom $Action failed with exit code $LASTEXITCODE." }
  } elseif ($Action -eq 'Build') {
    # Preserve the existing solution-wide build for projects without a hook.
    & nuget restore
    if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
    & dotnet build --configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
  } else {
    & node (Join-Path $root 'scripts/release-to-github.mjs') $Game $Project
    if ($LASTEXITCODE -ne 0) { throw 'GitHub packaging failed.' }
    $versionSource = Get-Content (Join-Path $projectDirectory 'AppVersion.cs') -Raw
    if ($versionSource -notmatch 'Value\s*=\s*"(\d+\.\d+\.\d+)"') { throw 'Could not read the release version.' }
    Compress-Archive -Path (Join-Path $projectDirectory 'dist/build/*') `
      -DestinationPath (Join-Path $projectDirectory "dist/$Game-$Project-$($Matches[1]).zip") -Force
  }
  if ($Action -eq 'Package' -and !(Get-ChildItem (Join-Path $projectDirectory 'dist') -Filter '*.zip' -File)) {
    throw 'Packaging produced no release ZIP.'
  }
} finally { Pop-Location }
