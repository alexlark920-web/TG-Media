# Puts the built libraries into a NuGet package. Called by build.ps1.
param([string[]]$Files, [string]$Commit, [string]$Cmake, [string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$number = [regex]::Match((Get-Content $Cmake -Raw), 'project\(TDLib VERSION ([0-9.]+)').Groups[1].Value
if (-not $number) { throw 'The version of TDLib was not found.' }
$short = $Commit.Substring(0, 9)
$version = "$number-g$short"
$target = Join-Path $Output "TgMedia.Tdlib.win-x64.$version.nupkg"
Remove-Item $target -ErrorAction Ignore
$zip = [IO.Compression.ZipFile]::Open($target, 'Create')
try {
    function Add-Text([string]$Name, [string]$Text) {
        $writer = [IO.StreamWriter]::new($zip.CreateEntry($Name).Open(), [Text.UTF8Encoding]::new($false))
        $writer.Write($Text); $writer.Dispose()
    }
    Add-Text 'TgMedia.Tdlib.win-x64.nuspec' @"
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>TgMedia.Tdlib.win-x64</id><version>$version</version><authors>TDLib, OpenSSL and zlib authors, Microsoft (C++ runtime)</authors><projectUrl>https://github.com/tdlib/td</projectUrl><description>TDLib built for TG-Media from commit $Commit. Licences: BSL-1.0 (TDLib), Apache-2.0 (OpenSSL), Zlib (zlib); the C++ runtime under the terms of Visual Studio.</description></metadata></package>
"@
    Add-Text '[Content_Types].xml' '<?xml version="1.0" encoding="utf-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="dll" ContentType="application/octet"/><Default Extension="nuspec" ContentType="application/octet"/></Types>'
    foreach ($file in $Files) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file, "runtimes/win-x64/native/$(Split-Path $file -Leaf)") | Out-Null
    }
}
finally { $zip.Dispose() }
"$target $([Math]::Round((Get-Item $target).Length / 1MB, 1)) MB"
