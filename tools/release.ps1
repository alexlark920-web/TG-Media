# Builds artifacts\release\TG-Media-Setup.exe: the installer with the app inside. The version comes from TG-Media.csproj.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Programs\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$version = ([xml](Get-Content "$root\TG-Media.csproj" -Raw)).SelectSingleNode('//Version').InnerText
$out = "$root\artifacts\release"
$app = "$out\app-$version"
# Without the keys every user would have to get their own.
$keys = if (Test-Path "$root\.env") { Get-Content "$root\.env" } else { @() }
if (-not ($keys -match '^TG_API_ID=\s*\d+\s*$') -or -not ($keys -match '^TG_API_HASH=\s*[0-9a-fA-F]{32}\s*$')) { throw 'Fill in TG_API_ID and TG_API_HASH in .env, see .env.example.' }
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

& $dotnet publish "$root\TG-Media.csproj" -c Release -r win-x64 --self-contained true -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'The app was not built.' }
& $dotnet build "$root\setup\TG-Media.Setup.csproj" -c Release -o "$out\setup" -p:Version=$version --nologo -v q
if ($LASTEXITCODE) { throw 'The installer was not built.' }
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = "$out\app.zip"
if (Test-Path $zip) { Remove-Item $zip }
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

# See setup\Package.cs: program, zip, length of the zip, mark.
$setup = "$out\TG-Media-Setup.exe"
$file = [IO.File]::Create($setup)
foreach ($part in "$out\setup\TG-Media-Setup.exe", $zip) {
    $in = [IO.File]::OpenRead($part)
    $in.CopyTo($file)
    $length = $in.Length
    $in.Dispose()
}
$file.Write([BitConverter]::GetBytes([long]$length), 0, 8)
$file.Write([Text.Encoding]::ASCII.GetBytes('TGMEDIA1'), 0, 8)
$file.Dispose()
"TG-Media $version, $([math]::Round((Get-Item $setup).Length / 1MB)) MB: $setup"
