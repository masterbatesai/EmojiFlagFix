<#
.SYNOPSIS
    EmojiFlagFix - make Windows show flag emoji by replacing the system emoji
    font (Segoe UI Emoji, seguiemj.ttf) with Noto Color Emoji renamed to
    "Segoe UI Emoji".

.DESCRIPTION
    Commands:
      menu         Interactive menu (default when run without arguments).
      status       Show which emoji font Windows is using and any pending change.
      install      Back up the original font and schedule the replacement for the
                   next restart (no Recovery Command Prompt needed).
      restore      Schedule the original Segoe UI Emoji to come back at next restart.
      cancel       Undo a scheduled install/restore before you restart.
      build        Create noto-segoe.ttf yourself from NotoColorEmoji-Regular.ttf
                   (the ttx name-swapping part of the guide, done automatically).
      removeextra  Remove other copies of "Segoe UI Emoji" that were installed for
                   one user (they hide the system font). Keeps a copy in backup\.
      recoverykit  Write a folder with apply.cmd / restore.cmd for the manual
                   Windows Recovery Command Prompt method (fallback).

    install / restore / cancel need an elevated (Administrator) PowerShell.
    The replacement happens during the next RESTART (not "Shut down", because
    Fast Startup skips the step that swaps the file).

.EXAMPLE
    .\EmojiFlagFix.ps1 status
.EXAMPLE
    .\EmojiFlagFix.ps1 install -FontPath .\noto-segoe.ttf -Reboot
.EXAMPLE
    .\EmojiFlagFix.ps1 restore
.EXAMPLE
    .\EmojiFlagFix.ps1 build -NotoPath .\NotoColorEmoji-Regular.ttf
.EXAMPLE
    .\EmojiFlagFix.ps1 recoverykit -OutDir E:\EmojiFlagFix-Recovery
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('menu', 'status', 'install', 'restore', 'cancel', 'build', 'removeextra', 'recoverykit')]
    [string]$Command = 'menu',

    # install: the renamed font to install (default: noto-segoe.ttf next to this script)
    # restore: the original font to put back (default: backup\seguiemj.original.ttf)
    [string]$FontPath,

    # build: the Noto Color Emoji font to rename
    [string]$NotoPath,
    # build: an original Segoe UI Emoji to copy names from (default: backup or system font)
    [string]$SegoePath,
    # build: output file (default: noto-segoe.ttf next to this script)
    [string]$OutPath,
    # build: name to look for in the Noto font's name records
    [string]$MatchName = 'Noto Color Emoji',

    # recoverykit: folder to create
    [string]$OutDir,

    # where the original seguiemj.ttf is backed up (default: backup next to this script)
    [string]$BackupDir,

    [switch]$Reboot,   # restart right after scheduling install/restore
    [switch]$Force,    # skip safety checks (font kind, already installed, overwrite)
    [switch]$DryRun    # show what would happen, change nothing
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

# ---------------------------------------------------------------- constants --

$ScriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $BackupDir) { $BackupDir = Join-Path $ScriptDir 'backup' }

$SystemFont     = Join-Path $env:windir 'Fonts\seguiemj.ttf'
$OriginalBackup = Join-Path $BackupDir 'seguiemj.original.ttf'
$DefaultPayload = Join-Path $ScriptDir 'noto-segoe.ttf'
$StageDir       = Join-Path $env:ProgramData 'EmojiFlagFix'
$StagedFile     = Join-Path $StageDir 'seguiemj.pending.ttf'
$SessionKey     = 'SYSTEM\CurrentControlSet\Control\Session Manager'
$PendingValue   = 'PendingFileRenameOperations'
$FamilyWanted   = 'Segoe UI Emoji'

# Well-known SIDs, so this works on any Windows display language.
$SidAdmins       = '*S-1-5-32-544'
$SidSystem       = '*S-1-5-18'
$SidUsers        = '*S-1-5-32-545'
$SidAppPackages  = '*S-1-15-2-1'
$SidRestrictedAP = '*S-1-15-2-2'
$SidTrustedInst  = '*S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'

if (-not ('EmojiFlagFix.SfntFont' -as [type])) {
    Add-Type -Path (Join-Path $ScriptDir 'FontFile.cs'), (Join-Path $ScriptDir 'src\FlatColor.cs'), (Join-Path $ScriptDir 'src\UserFonts.cs')
}

# ------------------------------------------------------------------ output --

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Write-Ok([string]$m)   { Write-Host "    OK  $m" -ForegroundColor Green }
function Write-Note([string]$m) { Write-Host "    $m" }
function Write-Warn([string]$m) { Write-Host "    WARNING: $m" -ForegroundColor Yellow }
function Write-Plan([string]$m) { Write-Host "    [dry run] would $m" -ForegroundColor Magenta }

function Format-Size([long]$b) { '{0:N1} MB' -f ($b / 1MB) }

# ------------------------------------------------------------------- fonts --

function Get-FontInfo([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    $item = Get-Item -LiteralPath $Path
    $info = [ordered]@{
        Path       = $item.FullName
        Size       = $item.Length
        Sha256     = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
        Valid      = $false
        Error      = $null
        Family     = $null
        Version    = $null
        Copyright  = $null
        Color      = $null
        IsSegoe    = $false   # family name is "Segoe UI Emoji"
        IsOriginal = $false   # Microsoft's own font
        Kind       = $null
    }
    try {
        $f = [EmojiFlagFix.SfntFont]::Load($item.FullName)
        $info.Valid     = $true
        $info.Family    = $f.FamilyName
        $info.Version   = $f.GetName(5)
        $info.Copyright = $f.GetName(0)
        $color = @('COLR', 'CBDT', 'sbix', 'SVG ') | Where-Object { $f.HasTable($_) } | ForEach-Object { $_.Trim() }
        $info.Color     = if ($color) { $color -join ', ' } else { 'none (black and white only)' }
        $info.IsSegoe   = ($info.Family -eq $FamilyWanted)
        $info.IsOriginal = $info.IsSegoe -and ("$($info.Copyright)" -match 'Microsoft')
        $info.Kind = if ($info.IsOriginal) { 'Original Microsoft Segoe UI Emoji (no flags)' }
                     elseif ($info.IsSegoe) { "Replacement font named Segoe UI Emoji ($($info.Copyright))" }
                     else { "Other font: '$($info.Family)'" }
    } catch {
        $info.Error = $_.Exception.Message
        $info.Kind  = "Unreadable: $($info.Error)"
    }
    [pscustomobject]$info
}

function Assert-FontFile([string]$Path, [string]$What) {
    if (-not $Path) { throw "No $What given." }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "$What not found: $Path" }
    $i = Get-FontInfo $Path
    if (-not $i.Valid) { throw "$What is not a usable font ($Path): $($i.Error)" }
    if ($i.Size -lt 1MB) { throw "$What is suspiciously small ($(Format-Size $i.Size)): $Path" }
    $i
}

# ---------------------------------------------------------------- system ----

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-Admin {
    if ($DryRun) { return }
    if (-not (Test-Admin)) {
        throw 'This needs Administrator rights. Run EmojiFlagFix.cmd (it asks for elevation), or start PowerShell with "Run as administrator".'
    }
}

function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $out = & $Exe @Arguments 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "$Exe $($Arguments -join ' ') failed (exit $LASTEXITCODE): $($out.Trim())" }
}

function Get-PendingOps {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($SessionKey)
    $raw = $key.GetValue($PendingValue, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    $key.Close()
    $list = @()
    if ($raw) {
        for ($i = 0; $i + 1 -lt $raw.Count; $i += 2) {
            $list += [pscustomobject]@{ Source = $raw[$i]; Target = $raw[$i + 1] }
        }
    }
    , $list
}

function Get-OurPendingOps {
    $all = Get-PendingOps
    @($all | Where-Object { $_.Target -like '*\Fonts\seguiemj.ttf' -or $_.Source -like "*$StagedFile" })
}

function Set-StagedAcl([string]$Path) {
    # Same readers as the stock font (Users, UWP apps), plus full control for
    # Administrators/SYSTEM/TrustedInstaller so it can be replaced again later.
    Invoke-Native 'icacls.exe' @($Path, '/inheritance:r', '/grant:r',
        "${SidAdmins}:F", "${SidSystem}:F", "${SidTrustedInst}:F",
        "${SidUsers}:RX", "${SidAppPackages}:RX", "${SidRestrictedAP}:RX")
}

function Request-Replacement([string]$Source, [string]$Label) {
    # Copies $Source next to Windows, unlocks seguiemj.ttf, and asks Windows
    # (MoveFileEx + MOVEFILE_DELAY_UNTIL_REBOOT) to swap the file during the
    # next restart, before any program has the font open.
    Assert-Admin
    if ([IO.Path]::GetPathRoot($StageDir) -ne [IO.Path]::GetPathRoot($SystemFont)) {
        throw "Staging folder $StageDir is not on the Windows drive."
    }

    Write-Step "Staging $Label"
    if ($DryRun) { Write-Plan "copy $Source -> $StagedFile" }
    else {
        New-Item -ItemType Directory -Force -Path $StageDir | Out-Null
        Copy-Item -LiteralPath $Source -Destination $StagedFile -Force
        $a = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
        $b = (Get-FileHash -LiteralPath $StagedFile -Algorithm SHA256).Hash
        if ($a -ne $b) { throw 'Staged copy does not match the source file.' }
        Set-StagedAcl $StagedFile
        Write-Ok $StagedFile
    }

    Write-Step 'Unlocking C:\Windows\Fonts\seguiemj.ttf (owned by TrustedInstaller)'
    if ($DryRun) { Write-Plan "takeown /A and grant Administrators+SYSTEM full control on $SystemFont" }
    else {
        Invoke-Native 'takeown.exe' @('/F', $SystemFont, '/A')
        Invoke-Native 'icacls.exe' @($SystemFont, '/grant', "${SidAdmins}:F", "${SidSystem}:F")
        Write-Ok 'Administrators can now replace the file'
    }

    Write-Step 'Scheduling the swap for the next restart'
    if ($DryRun) { Write-Plan "MoveFileEx($StagedFile -> $SystemFont, REPLACE_EXISTING | DELAY_UNTIL_REBOOT)" }
    else {
        # Drop any earlier request of ours so only the newest one runs.
        Remove-OurPendingOps -Quiet | Out-Null
        $flags = [EmojiFlagFix.NativeMethods]::MOVEFILE_REPLACE_EXISTING -bor [EmojiFlagFix.NativeMethods]::MOVEFILE_DELAY_UNTIL_REBOOT
        if (-not [EmojiFlagFix.NativeMethods]::MoveFileEx($StagedFile, $SystemFont, $flags)) {
            $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "MoveFileEx failed with Windows error $err. Use the recoverykit command instead."
        }
        if (-not (Get-OurPendingOps)) { throw 'Windows did not record the pending replacement.' }
        Write-Ok 'Windows will replace the font during the next restart'
    }
}

function Remove-OurPendingOps([switch]$Quiet) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($SessionKey, $true)
    try {
        $raw = $key.GetValue($PendingValue, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if (-not $raw) { return 0 }
        $keep = New-Object System.Collections.Generic.List[string]
        $removed = 0
        for ($i = 0; $i + 1 -lt $raw.Count; $i += 2) {
            $src = $raw[$i]; $dst = $raw[$i + 1]
            if ($src -like "*$StagedFile") { $removed++; continue }
            $keep.Add($src); $keep.Add($dst)
        }
        if ($removed -gt 0) {
            if ($keep.Count -eq 0) { $key.DeleteValue($PendingValue) }
            else { $key.SetValue($PendingValue, [string[]]$keep.ToArray(), [Microsoft.Win32.RegistryValueKind]::MultiString) }
        }
        if (-not $Quiet) { Write-Ok "Removed $removed pending request(s)" }
        $removed
    } finally { $key.Close() }
}

function Save-OriginalBackup {
    # Keeps a verified copy of Microsoft's font outside C:\Windows\Fonts.
    $cur = Get-FontInfo $SystemFont
    if (-not $cur -or -not $cur.IsOriginal) {
        if (Test-Path -LiteralPath $OriginalBackup) { Write-Ok "Original already backed up: $OriginalBackup" }
        else { Write-Warn "The system font is not Microsoft's original and no backup exists in $BackupDir. Restore will need -FontPath pointing to an original seguiemj.ttf." }
        return
    }
    $old = Get-FontInfo $OriginalBackup
    if ($old -and $old.Sha256 -eq $cur.Sha256) { Write-Ok "Original already backed up: $OriginalBackup"; return }
    if ($DryRun) { Write-Plan "copy $SystemFont -> $OriginalBackup"; return }
    New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
    if ($old) {
        $stamp = (Get-Item -LiteralPath $OriginalBackup).LastWriteTime.ToString('yyyyMMdd-HHmmss')
        Move-Item -LiteralPath $OriginalBackup -Destination (Join-Path $BackupDir "seguiemj.original-$stamp.ttf")
    }
    Copy-Item -LiteralPath $SystemFont -Destination $OriginalBackup
    if ((Get-FileHash -LiteralPath $OriginalBackup -Algorithm SHA256).Hash -ne $cur.Sha256) { throw 'Backup copy does not match the system font.' }
    Write-Ok "Backed up original ($($cur.Version)) to $OriginalBackup"
}

function Invoke-RebootPrompt {
    if ($DryRun) { return }
    if ($Reboot) { Write-Step 'Restarting in 10 seconds (Ctrl+C to stop)'; Start-Sleep 10; Restart-Computer -Force; return }
    Write-Host ''
    Write-Host '    Restart Windows to finish (Start > Power > Restart, NOT Shut down).' -ForegroundColor Yellow
    Write-Host '    Changed your mind? Run the "cancel" command before restarting.'
}

# --------------------------------------------------------------- commands ---

function Show-Status {
    $cur = Get-FontInfo $SystemFont
    Write-Host ''
    Write-Host 'System emoji font' -ForegroundColor Cyan
    if (-not $cur) { Write-Warn "$SystemFont is missing!" }
    else {
        Write-Note "File      : $($cur.Path)"
        Write-Note "Kind      : $($cur.Kind)"
        Write-Note "Version   : $($cur.Version)"
        Write-Note "Colour    : $($cur.Color)"
        Write-Note "Size      : $(Format-Size $cur.Size)   SHA256 $($cur.Sha256.Substring(0,16))..."
    }

    $pay = Get-FontInfo $DefaultPayload
    if ($pay -and $cur) {
        $same = if ($pay.Sha256 -eq $cur.Sha256) { 'INSTALLED (identical to the system font)' } else { 'not installed' }
        Write-Note "Flag font : $DefaultPayload - $same"
    }

    $bak = Get-FontInfo $OriginalBackup
    $bakText = if (-not $bak) { 'none yet (made automatically on install)' }
               elseif ($bak.IsOriginal) { "$OriginalBackup ($($bak.Version), verified Microsoft original)" }
               else { "$OriginalBackup - WARNING: not a Microsoft original!" }
    Write-Note "Backup    : $bakText"

    $ops = @(Get-OurPendingOps)
    if ($ops.Count -eq 0) { Write-Note 'Pending   : nothing scheduled' }
    else {
        foreach ($o in $ops) {
            $src = $o.Source -replace '^[*!0-9]*\\\?\?\\', ''
            $what = Get-FontInfo $src
            $desc = if ($what) { $what.Kind } else { $src }
            Write-Host "    Pending   : at next restart seguiemj.ttf becomes -> $desc" -ForegroundColor Yellow
        }
    }
    foreach ($x in [EmojiFlagFix.UserFonts]::Find()) {
        Write-Warn "Apps get another Segoe UI Emoji instead of the system one: $($x.File). Run 'removeextra' to remove it."
    }
    Write-Note ("Admin     : " + $(if (Test-Admin) { 'yes' } else { 'no (needed for install / restore / cancel)' }))
}

function Invoke-Install {
    $src = if ($FontPath) { $FontPath } else { $DefaultPayload }
    Write-Step "Checking $src"
    $new = Assert-FontFile $src 'Flag font'
    Write-Note "$($new.Kind), $($new.Version), colour: $($new.Color)"
    if (-not $new.IsSegoe -and -not $Force) {
        throw "Its family name is '$($new.Family)', not '$FamilyWanted', so Windows would not use it. Run 'build' first (or use -Force)."
    }
    if ($new.IsOriginal -and -not $Force) { throw 'That is the original Microsoft font. Use the restore command for that.' }
    Write-Ok 'Font looks right'

    $cur = Get-FontInfo $SystemFont
    if ($cur -and $cur.Sha256 -eq $new.Sha256 -and -not $Force) {
        Write-Ok 'This exact font is already installed. Nothing to do.'
        return
    }

    Write-Step 'Backing up the original Segoe UI Emoji'
    Save-OriginalBackup

    Request-Replacement $new.Path 'flag font'
    Show-ExtraWarning
    Invoke-RebootPrompt
}

function Invoke-Restore {
    $src = if ($FontPath) { $FontPath } else { $OriginalBackup }
    Write-Step "Checking $src"
    if (-not (Test-Path -LiteralPath $src)) {
        throw "No backup at $src. Pass -FontPath with a copy of the original seguiemj.ttf (any Windows 10/11 PC has one in C:\Windows\Fonts)."
    }
    $orig = Assert-FontFile $src 'Original font'
    Write-Note "$($orig.Kind), $($orig.Version)"
    if (-not $orig.IsOriginal -and -not $Force) { throw 'That file is not Microsoft''s Segoe UI Emoji (use -Force to install it anyway).' }
    Write-Ok 'Font looks right'

    $cur = Get-FontInfo $SystemFont
    if ($cur -and $cur.Sha256 -eq $orig.Sha256 -and @(Get-OurPendingOps).Count -eq 0 -and -not $Force) {
        Write-Ok 'The original font is already in place. Nothing to do.'
        return
    }
    Request-Replacement $orig.Path 'original Segoe UI Emoji'
    Show-ExtraWarning
    Invoke-RebootPrompt
}

function Show-ExtraWarning {
    $n = @([EmojiFlagFix.UserFonts]::Find()).Count
    if ($n -gt 0) { Write-Warn "$n other copy of Segoe UI Emoji is installed for a user and will hide this font. Run 'removeextra' too." }
}

function Invoke-RemoveExtra {
    Write-Step 'Looking for other copies of Segoe UI Emoji'
    $extra = @([EmojiFlagFix.UserFonts]::Find())
    if ($extra.Count -eq 0) { Write-Ok 'None found'; return }
    foreach ($x in $extra) {
        if ($DryRun) { Write-Plan "back up and uninstall $($x.File)"; continue }
        [EmojiFlagFix.UserFonts]::Remove($x, (Join-Path $BackupDir 'user-fonts'), [Action[string]] { param($m) Write-Note $m })
    }
    if (-not $DryRun) { Write-Ok 'Reopen your apps to see the change (or restart Windows)' }
}

function Invoke-Cancel {
    Assert-Admin
    Write-Step 'Cancelling scheduled font replacement'
    if ($DryRun) { Write-Plan 'remove our entries from PendingFileRenameOperations and delete the staged file'; return }
    $n = Remove-OurPendingOps
    if (Test-Path -LiteralPath $StagedFile) { Remove-Item -LiteralPath $StagedFile -Force; Write-Ok 'Deleted staged file' }
    if ($n -gt 0) {
        # Hand the untouched file back to TrustedInstaller like a stock install.
        try {
            Invoke-Native 'icacls.exe' @($SystemFont, '/grant:r', "${SidAdmins}:RX", "${SidSystem}:RX")
            Invoke-Native 'icacls.exe' @($SystemFont, '/setowner', 'NT SERVICE\TrustedInstaller')
            Write-Ok 'Gave seguiemj.ttf back to TrustedInstaller'
        } catch { Write-Warn "Could not reset ownership: $($_.Exception.Message)" }
    }
}

function Invoke-Build {
    if (-not $NotoPath) { throw 'Pass -NotoPath with NotoColorEmoji-Regular.ttf (download it from fonts.google.com/noto/specimen/Noto+Color+Emoji).' }
    $out = if ($OutPath) { $OutPath } else { $DefaultPayload }
    if ((Test-Path -LiteralPath $out) -and -not $Force) { throw "$out already exists. Use -OutPath or -Force." }

    $seg = $SegoePath
    if (-not $seg) {
        $seg = if ((Get-FontInfo $OriginalBackup) -and (Get-FontInfo $OriginalBackup).IsOriginal) { $OriginalBackup } else { $SystemFont }
    }
    Write-Step "Reading names from $seg"
    $segInfo = Assert-FontFile $seg 'Segoe UI Emoji'
    if (-not $segInfo.IsOriginal -and -not $Force) {
        throw "$seg is not Microsoft's original font. Pass -SegoePath with an original seguiemj.ttf."
    }
    Write-Step "Reading $NotoPath"
    $notoInfo = Assert-FontFile $NotoPath 'Noto font'
    Write-Note "$($notoInfo.Family), $($notoInfo.Version), colour: $($notoInfo.Color)"

    $noto  = [EmojiFlagFix.SfntFont]::Load((Resolve-Path -LiteralPath $NotoPath).Path)
    $segoe = [EmojiFlagFix.SfntFont]::Load((Resolve-Path -LiteralPath $seg).Path)

    Write-Step "Replacing every name record that contains '$MatchName'"
    $log = [EmojiFlagFix.SfntFont]::CopyNames($noto, $segoe, $MatchName)
    if ($log.Count -eq 0) { throw "No name record in $NotoPath contains '$MatchName'." }
    foreach ($l in $log) { Write-Note $l }

    if ([EmojiFlagFix.FlatColor]::Needed($noto)) {
        Write-Step "Adding flat-colour emoji for apps that can't read the newer format"
        try { [EmojiFlagFix.FlatColor]::Add($noto, [Action[string]] { param($m) Write-Note $m }) }
        catch { Write-Warn "Skipped, so some apps may show blanks: $($_.Exception.Message)" }
    }

    if ($DryRun) { Write-Plan "write $out"; return }
    $outFull = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($out)) { $out } else { Join-Path (Get-Location) $out }))
    $noto.Save($outFull)
    $check = Get-FontInfo $outFull
    if (-not $check.Valid -or -not $check.IsSegoe) { throw "Output check failed: family is '$($check.Family)'." }
    Write-Ok "Wrote $outFull ($(Format-Size $check.Size)), family '$($check.Family)'"
    Write-Note 'Next: run the install command.'
}

function Invoke-RecoveryKit {
    if (-not $OutDir) { throw 'Pass -OutDir, e.g. -OutDir E:\EmojiFlagFix-Recovery (a USB stick or a second drive is best).' }
    $src = if ($FontPath) { $FontPath } else { $DefaultPayload }
    $new = Assert-FontFile $src 'Flag font'
    if (-not $new.IsSegoe -and -not $Force) { throw "Family is '$($new.Family)', not '$FamilyWanted'." }

    $origSrc = $null
    $b = Get-FontInfo $OriginalBackup
    if ($b -and $b.IsOriginal) { $origSrc = $OriginalBackup }
    else { $c = Get-FontInfo $SystemFont; if ($c -and $c.IsOriginal) { $origSrc = $SystemFont } }

    Write-Step "Creating recovery kit in $OutDir"
    if ($DryRun) { Write-Plan "write apply.cmd, restore.cmd, README.txt and fonts to $OutDir"; return }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    Copy-Item -LiteralPath $new.Path -Destination (Join-Path $OutDir 'seguiemj.new.ttf') -Force
    if ($origSrc) { Copy-Item -LiteralPath $origSrc -Destination (Join-Path $OutDir 'seguiemj.original.ttf') -Force }
    else { Write-Warn 'No original Segoe UI Emoji available - restore.cmd will not work until you add seguiemj.original.ttf.' }

    $finder = @'
set "WINDRIVE="
if not "%~1"=="" set "WINDRIVE=%~1:" & goto found
for %%D in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if exist "%%D:\Windows\explorer.exe" if exist "%%D:\Windows\Fonts\seguiemj.ttf" (
    if defined WINDRIVE (
      echo Found more than one Windows folder: !WINDRIVE! and %%D:
      echo Run this script again with the right letter, for example:  %~nx0 D
      goto end
    )
    set "WINDRIVE=%%D:"
  )
)
if not defined WINDRIVE (
  echo Could not find X:\Windows\Fonts\seguiemj.ttf on any drive.
  echo Run this script again with the drive letter, for example:  %~nx0 D
  goto end
)
:found
set "TARGET=%WINDRIVE%\Windows\Fonts\seguiemj.ttf"
echo Windows is on %WINDRIVE%
'@

    $apply = @"
@echo off
setlocal EnableDelayedExpansion
rem EmojiFlagFix recovery kit - run from the Windows Recovery Command Prompt.
set "KIT=%~dp0"
if not exist "%KIT%seguiemj.new.ttf" echo seguiemj.new.ttf is missing next to this script. & goto end
$finder
if not exist "%KIT%seguiemj.before-apply.ttf" copy "%TARGET%" "%KIT%seguiemj.before-apply.ttf" >nul
copy /Y "%KIT%seguiemj.new.ttf" "%TARGET%"
if errorlevel 1 echo COPY FAILED - nothing was changed. & goto end
echo Done. Close this window and choose Continue to start Windows.
:end
endlocal
"@

    $restore = @"
@echo off
setlocal EnableDelayedExpansion
rem EmojiFlagFix recovery kit - puts the original Segoe UI Emoji back.
set "KIT=%~dp0"
if not exist "%KIT%seguiemj.original.ttf" echo seguiemj.original.ttf is missing next to this script. & goto end
$finder
copy /Y "%KIT%seguiemj.original.ttf" "%TARGET%"
if errorlevel 1 echo COPY FAILED - nothing was changed. & goto end
echo Done. Close this window and choose Continue to start Windows.
:end
endlocal
"@

    $readme = @"
EmojiFlagFix recovery kit
=========================
Use this only if the normal "install" command did not work.

1. Settings > System > Recovery > Advanced startup > Restart now.
2. Troubleshoot > Advanced options > Command Prompt.
   (If BitLocker asks for a recovery key, you need that key first.)
3. Drive letters are different in Recovery. Find this folder by trying:
       dir C:\$(Split-Path -Leaf $OutDir)
       dir D:\$(Split-Path -Leaf $OutDir)
       dir E:\$(Split-Path -Leaf $OutDir)
4. Run apply.cmd from it, e.g.:   E:\$(Split-Path -Leaf $OutDir)\apply.cmd
   It finds the Windows drive by itself and keeps a copy of the font it
   replaces as seguiemj.before-apply.ttf.
5. Close the window and choose Continue.

To undo: same steps, but run restore.cmd.
"@
    # cmd.exe needs CRLF line endings and plain ASCII.
    $enc = New-Object System.Text.ASCIIEncoding
    [IO.File]::WriteAllText((Join-Path $OutDir 'apply.cmd'),   ($apply   -replace "`r?`n", "`r`n"), $enc)
    [IO.File]::WriteAllText((Join-Path $OutDir 'restore.cmd'), ($restore -replace "`r?`n", "`r`n"), $enc)
    [IO.File]::WriteAllText((Join-Path $OutDir 'README.txt'),  ($readme  -replace "`r?`n", "`r`n"), $enc)
    Write-Ok "Kit ready: $OutDir (see README.txt inside)"
}

function Read-PathDefault([string]$Prompt, [string]$Default) {
    $v = Read-Host "$Prompt [$Default]"
    $v = $v.Trim().Trim('"')
    if ($v) { $v } else { $Default }
}

function Show-Menu {
    while ($true) {
        Clear-Host
        Write-Host 'EmojiFlagFix - flag emoji for Windows' -ForegroundColor White
        Show-Status
        Write-Host ''
        Write-Host '  1) Install flag font (Noto Color Emoji as Segoe UI Emoji)'
        Write-Host '  2) Restore the original Segoe UI Emoji'
        Write-Host '  3) Cancel a scheduled change (before restarting)'
        Write-Host '  4) Build noto-segoe.ttf from a Noto Color Emoji download'
        Write-Host '  5) Create a Recovery Command Prompt kit (manual fallback)'
        Write-Host '  6) Restart Windows now'
        Write-Host '  Q) Quit'
        $choice = (Read-Host 'Choose').Trim().ToUpperInvariant()
        try {
            switch ($choice) {
                '1' { $script:FontPath = Read-PathDefault 'Flag font' $DefaultPayload; Invoke-Install }
                '2' { $script:FontPath = Read-PathDefault 'Original font' $OriginalBackup; Invoke-Restore }
                '3' { Invoke-Cancel }
                '4' {
                    $script:NotoPath = Read-PathDefault 'NotoColorEmoji-Regular.ttf' (Join-Path $ScriptDir 'NotoColorEmoji-Regular.ttf')
                    $script:OutPath  = Read-PathDefault 'Output file' $DefaultPayload
                    if (Test-Path -LiteralPath $OutPath) { $script:Force = ((Read-Host "$OutPath exists. Overwrite? (y/N)") -match '^[yY]') }
                    Invoke-Build
                }
                '5' { $script:OutDir = Read-PathDefault 'Kit folder (USB stick or 2nd drive)' 'D:\EmojiFlagFix-Recovery'; Invoke-RecoveryKit }
                '6' { if ((Read-Host 'Restart now? (y/N)') -match '^[yY]') { Restart-Computer -Force } }
                'Q' { return }
                default { Write-Host 'Unknown choice.' }
            }
        } catch {
            Write-Host ''
            Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        }
        Write-Host ''
        Read-Host 'Press Enter to go back to the menu' | Out-Null
    }
}

# ------------------------------------------------------------------- main ---

try {
    switch ($Command) {
        'menu'        { Show-Menu }
        'status'      { Show-Status }
        'install'     { Invoke-Install }
        'restore'     { Invoke-Restore }
        'cancel'      { Invoke-Cancel }
        'build'       { Invoke-Build }
        'removeextra' { Invoke-RemoveExtra }
        'recoverykit' { Invoke-RecoveryKit }
    }
} catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
