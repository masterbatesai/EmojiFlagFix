# Regenerates FLAGS.md (the flag test page) from Unicode's official emoji list,
# so it always contains every flag emoji and none are mistyped.
#
#   powershell -ExecutionPolicy Bypass -File tools\make-flags-page.ps1
#   ... -SequencesFile emoji-sequences.txt   (use a local copy instead of downloading)
param(
    [string]$SequencesFile,
    [string]$Out = (Join-Path (Split-Path -Parent $PSScriptRoot) 'FLAGS.md'),
    [int]$Columns = 6
)
$ErrorActionPreference = 'Stop'
$Url = 'https://unicode.org/Public/emoji/latest/emoji-sequences.txt'

if ($SequencesFile) { $raw = [IO.File]::ReadAllText((Resolve-Path $SequencesFile), [Text.Encoding]::UTF8) }
else {
    Write-Host "Downloading $Url"
    $raw = (New-Object Net.WebClient -Property @{ Encoding = [Text.Encoding]::UTF8 }).DownloadString($Url)
}

function Join-CodePoint([int[]]$cps) { ($cps | ForEach-Object { [char]::ConvertFromUtf32($_) }) -join '' }

$version = if ($raw -match '(?m)^# Version: (.+)$') { $Matches[1].Trim() } else { '?' }
$flags = @(); $tags = @()
foreach ($line in $raw -split "`n") {
    if ($line -notmatch '^([0-9A-F ]+?)\s*;\s*(RGI_Emoji_Flag_Sequence|RGI_Emoji_Tag_Sequence)\s*;\s*flag: ([^#]+?)\s*#\s*E([\d.]+)') { continue }
    $item = [pscustomobject]@{
        Emoji = Join-CodePoint ($Matches[1].Trim() -split '\s+' | ForEach-Object { [Convert]::ToInt32($_, 16) })
        Name  = $Matches[3].Trim()
        Since = $Matches[4]
    }
    if ($Matches[2] -eq 'RGI_Emoji_Flag_Sequence') { $flags += $item } else { $tags += $item }
}
if ($flags.Count -lt 250) { throw "Only found $($flags.Count) flags - the Unicode file format may have changed." }
$flags = $flags | Sort-Object Name

$sb = New-Object System.Text.StringBuilder
function L([string]$s = '') { [void]$sb.Append($s + "`n") }
function Grid($items) {
    L ('|' + (' |' * $Columns))
    L ('|' + (':-:|' * $Columns))
    for ($i = 0; $i -lt $items.Count; $i += $Columns) {
        $cells = @($items[$i..([Math]::Min($i + $Columns, $items.Count) - 1)] | ForEach-Object { "<big>$($_.Emoji)</big><br>$($_.Name)" })
        while ($cells.Count -lt $Columns) { $cells += ' ' }
        L ('| ' + ($cells -join ' | ') + ' |')
    }
    L
}

$ua = Join-CodePoint 0x1F1FA,0x1F1E6; $jp = Join-CodePoint 0x1F1EF,0x1F1F5; $br = Join-CodePoint 0x1F1E7,0x1F1F7
$black = Join-CodePoint 0x1F3F4

L '# Flag emoji test'
L
L 'Open this page in **Microsoft Edge** or **Google Chrome** on Windows to check whether Emoji Flag Fix is working.'
L
L '| Working | Not working |'
L '|:-:|:-:|'
L "| $ua $jp $br shown as **flags** | the same flags shown as **letters**, like UA JP BR |"
L
L '- **Just installed?** Restart Windows first, then close every browser window and open the browser again.'
L '- **Firefox shows flags either way** because it has its own emoji font, so it can''t tell you anything. Use Edge or Chrome.'
L '- **Phones and Macs always show flags.** This test only means something on Windows.'
L '- **Letters for just one or two flags** usually means that flag is newer than the font. Check for a newer Emoji Flag Fix release.'
L
L '## Everyday emoji'
L
L 'These should look the same before and after the fix (only the drawing style changes). If they''re missing, the emoji font itself is broken. Use **Restore original** in the app.'
L
L ('<big>' + (Join-CodePoint 0x1F600) + ' ' + (Join-CodePoint 0x1F602) + ' ' + (Join-CodePoint 0x1F44D) + ' ' +
   (Join-CodePoint 0x2764,0xFE0F) + ' ' + (Join-CodePoint 0x1F525) + ' ' + (Join-CodePoint 0x1F389) + ' ' +
   (Join-CodePoint 0x1F431) + ' ' + (Join-CodePoint 0x1F355) + '</big>')
L
L "## All country and region flags ($($flags.Count))"
L
L 'Every flag in Unicode, A to Z, including the European Union and the United Nations.'
L
Grid $flags
L "## England, Scotland and Wales ($($tags.Count))"
L
L "These are built differently from country flags. Without the fix they usually show as a plain black flag $black."
L
Grid $tags
L '## Flags that work even without the fix'
L
L 'Windows'' own emoji font already has these, so they don''t prove anything:'
L ('<big>' + (Join-CodePoint 0x1F3F3,0xFE0F,0x200D,0x1F308) + ' ' + (Join-CodePoint 0x1F3F3,0xFE0F,0x200D,0x26A7,0xFE0F) + ' ' +
   (Join-CodePoint 0x1F3F4,0x200D,0x2620,0xFE0F) + ' ' + (Join-CodePoint 0x1F3C1) + ' ' + (Join-CodePoint 0x1F6A9) + ' ' +
   (Join-CodePoint 0x1F38C) + ' ' + $black + ' ' + (Join-CodePoint 0x1F3F3,0xFE0F) + '</big>')
L
L '---'
L
L "Flag list: Unicode Emoji $version ([emoji-sequences.txt]($Url)). Regenerate this page with ``tools\make-flags-page.ps1``."
L
L 'Not working after install and restart? [Open an issue](https://codeberg.org/masterbates/EmojiFlagFix/issues) and say which Windows version and browser you use.'

[IO.File]::WriteAllText($Out, $sb.ToString(), (New-Object System.Text.UTF8Encoding $false))
Write-Host "Wrote $Out ($($flags.Count) flags + $($tags.Count) subdivision flags, Unicode $version)"
