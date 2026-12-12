# Builds EmojiFlagFix.exe with the C# compiler that ships with Windows (.NET Framework 4.8).
#
#   powershell -ExecutionPolicy Bypass -File build.ps1 [-Version 1.2.0] [-Out path] [-AsInvoker]
#
#   -Version     version stamped into the exe (accepts "1.2.0" or "v1.2.0"; default 1.1.0)
#   -Out         output exe (default: EmojiFlagFix.exe next to this script)
#   -AsInvoker   build without the admin requirement (only for testing the window)
#
# Generated files (icon, logo, version info) go to .\obj\ and are not committed.
param(
    [string]$Version = '1.1.0',
    [string]$Out,
    [switch]$AsInvoker
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src  = Join-Path $root 'src'
$obj  = Join-Path $root 'obj'
if (-not $Out) { $Out = Join-Path $root 'EmojiFlagFix.exe' }
New-Item -ItemType Directory -Force -Path $obj | Out-Null

$v = $Version.TrimStart('v', 'V')
if ($v -notmatch '^\d+(\.\d+){0,3}$') { throw "Version '$Version' is not like 1.2.0" }
$parts = @($v.Split('.')) + @('0', '0', '0', '0')
$v4 = ($parts[0..3]) -join '.'

$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw '.NET Framework 4.x C# compiler not found.' }

$font = Join-Path $root 'noto-segoe.ttf'
if (-not (Test-Path $font)) { throw "Missing $font (the font that gets built into the exe)." }

# 1. Logo -> obj\app.ico + obj\logo.png
Write-Host '==> Drawing the logo'
$ico = Join-Path $obj 'app.ico'
$png = Join-Path $obj 'logo.png'
Add-Type -AssemblyName System.Drawing
if (-not ('IconArt' -as [type])) { Add-Type -Path (Join-Path $src 'IconArt.cs') -ReferencedAssemblies System.Drawing }
[IconArt]::WriteIco($ico, [int[]](16, 20, 24, 32, 40, 48, 64, 128, 256))
[IconArt]::WritePng($png, 128)

# 2. Version info
$info = Join-Path $obj 'AssemblyInfo.g.cs'
@"
using System.Reflection;
[assembly: AssemblyTitle("Emoji Flag Fix")]
[assembly: AssemblyDescription("Shows flag emoji in Windows by replacing Segoe UI Emoji with Noto Color Emoji")]
[assembly: AssemblyProduct("Emoji Flag Fix")]
[assembly: AssemblyCopyright("MIT License. Built-in font: Noto Color Emoji (c) Google, SIL Open Font License 1.1")]
[assembly: AssemblyVersion("$v4")]
[assembly: AssemblyFileVersion("$v4")]
[assembly: AssemblyInformationalVersion("$v")]
"@ | Set-Content -Path $info -Encoding UTF8

# 3. Manifest (admin, or asInvoker for test builds)
$manifest = Join-Path $src 'app.manifest'
if ($AsInvoker) {
    $tmp = Join-Path $obj 'asInvoker.manifest'
    (Get-Content $manifest -Raw) -replace 'requireAdministrator', 'asInvoker' | Set-Content $tmp -Encoding UTF8
    $manifest = $tmp
}

# 4. Compile
Write-Host "==> Compiling version $v"
$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out) | Out-Null
$cscArgs = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001',
    "/out:$Out",
    "/win32icon:$ico",
    "/win32manifest:$manifest",
    "/resource:$font,EmojiFlagFix.noto-segoe.ttf",
    "/resource:$ico,EmojiFlagFix.app.ico",
    "/resource:$png,EmojiFlagFix.logo.png",
    '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    (Join-Path $src 'MainForm.cs'), (Join-Path $src 'Engine.cs'), (Join-Path $src 'FlatColor.cs'),
    (Join-Path $src 'UserFonts.cs'), (Join-Path $root 'FontFile.cs'), $info
)
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compile failed (exit $LASTEXITCODE)." }
$hash = (Get-FileHash $Out -Algorithm SHA256).Hash
Write-Host ("==> Built {0} ({1:N1} MB)" -f $Out, ((Get-Item $Out).Length / 1MB)) -ForegroundColor Green
Write-Host "    SHA256 $hash"
