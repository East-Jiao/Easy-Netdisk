[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.3.0',
    [string]$Resources = (Join-Path $PSScriptRoot '..\..\EasyNetdisk.Client\Resources'),
    [switch]$SmokeTest
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$release = Join-Path $root 'Release'
$source = Join-Path $release 'Windows'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$icon = (Resolve-Path -LiteralPath (Join-Path $Resources 'AppIcon\disk.ico')).Path
$logo = (Resolve-Path -LiteralPath (Join-Path $Resources 'Images\wing.png')).Path
$sky = (Resolve-Path -LiteralPath (Join-Path $Resources 'Images\sky.jpg')).Path
$build = Join-Path $root ('work\setup-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -Path $build -ItemType Directory
$archive = Join-Path $build 'client.zip'
$meta = Join-Path $build 'Build.cs'
$remove = Join-Path $build 'EasyNetdisk.Uninstall.exe'
$setup = Join-Path $build 'EasyNetdisk-Setup.exe'
$checker = Join-Path $build 'Check.exe'
$attributes = @(
    '/nologo', '/optimize+', '/platform:x64', '/codepage:65001', '/warnaserror+',
    "/win32icon:$icon", "/win32manifest:$PSScriptRoot\app.manifest",
    "/resource:$PSScriptRoot\Window.xaml,Window.xaml", "/resource:$sky,sky.jpg", "/resource:$logo,wing.png",
    '/reference:System.IO.Compression.dll', '/reference:System.Xaml.dll', '/reference:Microsoft.CSharp.dll',
    "/reference:$framework\WPF\WindowsBase.dll", "/reference:$framework\WPF\PresentationCore.dll",
    "/reference:$framework\WPF\PresentationFramework.dll",
    $meta, "$PSScriptRoot\Installer.cs", "$PSScriptRoot\Dialog.cs"
)

function Write-PackageMetadata([string]$Checksum, [long]$Bytes) {
    $code = @"
using System.Reflection;
[assembly: AssemblyTitle("EasyNetdisk")]
[assembly: AssemblyProduct("EasyNetdisk")]
[assembly: AssemblyFileVersion("$Version.0")]
[assembly: AssemblyVersion("$Version.0")]
internal static class Build {
    public const string Version = "$Version";
    public const string ArchiveHash = "$Checksum";
    public const long Bytes = ${Bytes}L;
}
"@
    Set-Content -LiteralPath $meta -Value $code -Encoding UTF8
}

if ($SmokeTest) {
    $source = Join-Path $build 'sample'
    $nested = New-Item -Path (Join-Path $source 'Assets\images') -ItemType Directory
    Set-Content -LiteralPath (Join-Path $source 'EasyNetdisk.Client.exe') -Value 'inactive test fixture'
    Set-Content -LiteralPath (Join-Path $nested.FullName 'photo.cfg') -Value 'sample'
}
if (!(Test-Path -LiteralPath (Join-Path $source 'EasyNetdisk.Client.exe') -PathType Leaf)) {
    throw 'Publish EasyNetdisk.Client into Release\Windows first.'
}
if ((Get-Item -LiteralPath $source -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Publish directory must not be a link.'
}
$entries = @(Get-ChildItem -LiteralPath $source -Force -Recurse)
if ($entries | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
    throw 'Publish folder contains symbolic links or reparse points.'
}
$files = @($entries | Where-Object { -not $_.PSIsContainer })
if ($files | Where-Object { $_.Name -match '^\.env($|\.)|\.(key|pfx|p12|pem|db|sqlite|keystore)$' }) {
    throw 'Publish folder contains a potential secret or database. Review it before packaging.'
}

Write-PackageMetadata '' 0
& $csc '/target:winexe' '/define:REMOVE' "/out:$remove" @attributes
if ($LASTEXITCODE -ne 0) { throw 'Failed to compile uninstaller.' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($item in $files) {
        $name = $item.FullName.Substring($source.Length + 1).Replace('\','/')
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.FullName, $name)
    }
    $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $remove, 'EasyNetdisk.Uninstall.exe')
    $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $icon, 'EasyNetdisk.ico')
} finally { $zip.Dispose() }

$bytes = ($files | Measure-Object -Property Length -Sum).Sum + (Get-Item -LiteralPath $remove).Length + (Get-Item -LiteralPath $icon).Length
Write-PackageMetadata (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash $bytes
& $csc '/nologo' '/target:exe' '/platform:x64' "/out:$checker" '/reference:System.IO.Compression.dll' $meta "$PSScriptRoot\Check.cs"
if ($LASTEXITCODE -ne 0) { throw 'Failed to compile package verifier.' }
if ($SmokeTest) {
    & $csc '/target:exe' '/define:SMOKE' "/out:$setup" "/resource:$archive,client.zip" @attributes "$PSScriptRoot\Smoke.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Failed to compile smoke test.' }
    & $checker $setup $source
    if ($LASTEXITCODE -ne 0) { throw 'Package verification failed.' }
    & $setup
    if ($LASTEXITCODE -ne 0) { throw 'Isolated smoke test failed.' }
    Write-Output "Test directory: $build"
} else {
    & $csc '/target:winexe' "/out:$setup" "/resource:$archive,client.zip" @attributes
    if ($LASTEXITCODE -ne 0) { throw 'Failed to compile setup.' }
    & $checker $setup $source
    if ($LASTEXITCODE -ne 0) { throw 'Package verification failed.' }
    $output = Join-Path $release 'EasyNetdisk-Setup.exe'
    Copy-Item -LiteralPath $setup -Destination $output -Force
    Get-FileHash -LiteralPath $output -Algorithm SHA256
}
# Artifacts in work/ are ignored by Git. Keep diagnostic files if packaging fails.
foreach ($file in @($archive, $setup, $remove, $meta, $checker)) {
    Remove-Item -LiteralPath $file -Force
}
if (!(Get-ChildItem -LiteralPath $build -Force)) { Remove-Item -LiteralPath $build }
