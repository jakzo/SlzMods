param(
  [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
  [switch]$Test
)
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path $vswhere)) { throw 'Install Visual Studio C++ Build Tools and a Windows 10 SDK.' }
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$installation) { throw 'No Visual Studio x64 C++ toolchain found.' }
$toolset = Get-ChildItem (Join-Path $installation 'VC\Tools\MSVC') -Directory |
  Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
$compiler = Join-Path $toolset 'bin\Hostx64\x64\cl.exe'
$sdk = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
if (!(Test-Path (Join-Path $sdk 'Include'))) { $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10' }
$version = Get-ChildItem (Join-Path $sdk 'Include') -Directory |
  Where-Object { (Test-Path (Join-Path $_.FullName 'ucrt')) -and (Test-Path (Join-Path $_.FullName 'um')) } |
  Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$version) { throw 'No Windows SDK with ucrt and um headers found.' }
$output = Join-Path $PSScriptRoot "bin\$Configuration"
New-Item -ItemType Directory -Path $output -Force | Out-Null
$savedInclude, $savedLib = $env:INCLUDE, $env:LIB
try {
  $env:INCLUDE = "$toolset\include;$sdk\Include\$version\ucrt;$sdk\Include\$version\shared;$sdk\Include\$version\um"
  $env:LIB = "$toolset\lib\x64;$sdk\Lib\$version\ucrt\x64;$sdk\Lib\$version\um\x64"
  $optimization = if ($Configuration -eq 'Release') { '/O2' } else { '/Od' }
  & $compiler /nologo /std:c++17 /W4 /WX /MT /LD $optimization /EHsc `
    (Join-Path $PSScriptRoot 'input_backend.cpp') (Join-Path $PSScriptRoot 'action_backend.cpp') "/Fo$output\\" `
    /link /Brepro "/OUT:$output\FrameFix.Input.dll" "/IMPLIB:$output\FrameFix.Input.lib" kernel32.lib
  if ($LASTEXITCODE -ne 0) { throw "Native build failed ($LASTEXITCODE)." }
  if ($Test) {
  & $compiler /nologo /std:c++17 /W4 /WX /MT $optimization /EHsc `
    (Join-Path $PSScriptRoot '../dev/NativeTests/test_backend.cpp') "/Fo$output\test_backend.obj" `
    /link "/OUT:$output\test_backend.exe" "$output\FrameFix.Input.lib" kernel32.lib
  if ($LASTEXITCODE -ne 0) { throw "Native test build failed ($LASTEXITCODE)." }
  & "$output\test_backend.exe"
  if ($LASTEXITCODE -ne 0) { throw "Native sampler checks failed ($LASTEXITCODE)." }
  & $compiler /nologo /std:c++17 /W4 /WX /MT $optimization /EHsc `
    (Join-Path $PSScriptRoot '../dev/NativeTests/test_actions.cpp') "/Fo$output\test_actions.obj" `
    /link "/OUT:$output\test_actions.exe" "$output\FrameFix.Input.lib" kernel32.lib
  if ($LASTEXITCODE -ne 0) { throw "Native action test build failed ($LASTEXITCODE)." }
  & "$output\test_actions.exe"
  if ($LASTEXITCODE -ne 0) { throw "Native action checks failed ($LASTEXITCODE)." }
  }
} finally {
  $env:INCLUDE, $env:LIB = $savedInclude, $savedLib
}
