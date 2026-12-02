param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'

if (!$SkipBuild) {
  & dotnet build (Join-Path $PSScriptRoot 'FrameFix.csproj') -c Release -p:CopyIntoGameAfterBuild=false --nologo
  if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
}

$versionSource = Get-Content (Join-Path $PSScriptRoot 'AppVersion.cs') -Raw
if ($versionSource -notmatch 'Value\s*=\s*"(\d+\.\d+\.\d+)"') { throw 'Could not read the mod version.' }
$version = $Matches[1]
$files = [ordered]@{
  'Mods/FrameFix.dll' = 'bin/Release/FrameFix.dll'
  'README.md' = 'README.md'
  'CHANGELOG.md' = 'CHANGELOG.md'
}
foreach ($file in $files.Values) {
  if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $file) -PathType Leaf)) { throw "Missing package input: $file" }
}

$output = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$target = Join-Path $output "BoneworksFrameFix-$version.zip"
$temporary = Join-Path $output ([guid]::NewGuid().ToString() + '.zip')
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
try {
  $archive = [System.IO.Compression.ZipFile]::Open($temporary, [System.IO.Compression.ZipArchiveMode]::Create)
  try {
    foreach ($entry in $files.GetEnumerator()) {
      [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $archive, (Join-Path $PSScriptRoot $entry.Value), $entry.Key,
        [System.IO.Compression.CompressionLevel]::Optimal
      ) | Out-Null
    }
  } finally { $archive.Dispose() }
  Move-Item -LiteralPath $temporary -Destination $target -Force
} finally {
  if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
}
Write-Output $target
