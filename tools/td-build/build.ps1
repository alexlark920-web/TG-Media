# Builds the TDLib package of the program from a commit of github.com/tdlib/td into .\packages.
# Needs Visual Studio 2022 with C++; CMake, Ninja, OpenSSL, zlib and gperf come from vcpkg into the work folder, nothing is installed.
# The commit decides the version of the package: put the same version into both .csproj files.
param(
    [string]$Commit = 'ee3379b451a1abcbaec374481991b5edcb3e412f',
    [string]$Work = (Join-Path $env:TEMP 'tdlib-build'),
    [int]$Parallel = [Math]::Max(1, [Environment]::ProcessorCount - 5)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with code $LASTEXITCODE" }
}

$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with C++ was not found.' }
New-Item -ItemType Directory -Force $Work, "$Work\triplets", "$root\packages" | Out-Null

if (-not (Test-Path "$Work\td")) { Invoke-Tool git @('clone', '-q', '--filter=blob:none', '--no-checkout', 'https://github.com/tdlib/td.git', "$Work\td") }
Invoke-Tool git @('-C', "$Work\td", 'fetch', '-q', 'origin')
Invoke-Tool git @('-C', "$Work\td", 'checkout', '-q', $Commit)
if (-not (Test-Path "$Work\vcpkg")) { Invoke-Tool git @('clone', '-q', '--depth', '1', 'https://github.com/microsoft/vcpkg.git', "$Work\vcpkg") }
if (-not (Test-Path "$Work\vcpkg\vcpkg.exe")) { Invoke-Tool "$Work\vcpkg\bootstrap-vcpkg.bat" @('-disableMetrics') }

$triplet = 'x64-windows-rel'
@('set(VCPKG_TARGET_ARCHITECTURE x64)', 'set(VCPKG_CRT_LINKAGE dynamic)', 'set(VCPKG_LIBRARY_LINKAGE dynamic)', 'set(VCPKG_BUILD_TYPE release)') |
    Set-Content "$Work\triplets\$triplet.cmake"
Invoke-Tool "$Work\vcpkg\vcpkg.exe" @('install', "openssl:$triplet", "zlib:$triplet", "gperf:$triplet", "--overlay-triplets=$Work\triplets", '--clean-buildtrees-after-build', '--disable-metrics')

# Perl of vcpkg brings a CMake of its own that looks for ccache.
$tools = Get-ChildItem "$Work\vcpkg\downloads\tools" -Recurse -Include cmake.exe, ninja.exe | Where-Object FullName -NotMatch '\\perl\\'
$cmake = ($tools | Where-Object Name -eq cmake.exe | Select-Object -Last 1).FullName
$ninja = ($tools | Where-Object Name -eq ninja.exe | Select-Object -Last 1).FullName
& "$env:ComSpec" /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && set" | ForEach-Object {
    if ($_ -match '^([^=]+)=(.*)$') { Set-Item "env:$($Matches[1])" $Matches[2] }
}
Invoke-Tool $cmake @('-S', "$Work\td", '-B', "$Work\out", '-G', 'Ninja', "-DCMAKE_MAKE_PROGRAM=$ninja", '-DCMAKE_BUILD_TYPE=Release', '-DCCACHE_FOUND=0',
    "-DCMAKE_TOOLCHAIN_FILE=$Work\vcpkg\scripts\buildsystems\vcpkg.cmake", "-DVCPKG_TARGET_TRIPLET=$triplet", "-DVCPKG_OVERLAY_TRIPLETS=$Work\triplets",
    "-DGPERF_EXECUTABLE=$Work\vcpkg\installed\$triplet\tools\gperf\gperf.exe")
Invoke-Tool $cmake @('--build', "$Work\out", '--target', 'tdjson', '--parallel', "$Parallel")

# The C++ runtime goes along: a clean Windows does not have it.
$crt = Get-ChildItem "$vs\VC\Redist\MSVC\*\x64\*.CRT" -Directory | Sort-Object FullName | Select-Object -Last 1
$files = @("$Work\out\tdjson.dll") + ('libcrypto-3-x64.dll', 'libssl-3-x64.dll', 'libz.dll' | ForEach-Object { "$Work\vcpkg\installed\$triplet\bin\$_" }) +
    ('msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll' | ForEach-Object { "$($crt.FullName)\$_" })
& "$PSScriptRoot\pack.ps1" -Files $files -Commit $Commit -Cmake "$Work\td\CMakeLists.txt" -Output "$root\packages"
