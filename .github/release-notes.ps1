# Release notes from the commits since the previous release tag (v*): one entry per commit, its
# subject in bold and its body below (Co-Authored-By lines dropped), then the compare link.
# Usage: release-notes.ps1 <new tag> <output file>. Needs the full history (fetch-depth: 0).
param([Parameter(Mandatory)][string]$Tag, [Parameter(Mandatory)][string]$Out)

$repo = $env:GITHUB_REPOSITORY
if (-not $repo) { $repo = 'guillaumepaulhe/VAGEDCSuitePlus' }

$prev = git describe --tags --abbrev=0 --match 'v*' HEAD 2>$null
$range = if ($prev) { "$prev..HEAD" } else { 'HEAD' }

# Fields split by 0x1F, commits by 0x1E: commit bodies may contain anything else.
$log = git log $range --no-merges --format='%h%x1F%s%x1F%b%x1E'
$lines = @("## Changes", "")
foreach ($c in (($log -join "`n") -split [char]0x1E)) {
    $f = $c.Trim() -split [char]0x1F
    if ($f.Count -lt 2) { continue }
    $lines += "- **$($f[1].Trim())** ($($f[0].Trim()))"
    if ($f.Count -ge 3) {
        foreach ($b in ($f[2] -split "`n")) {
            if ($b -match '^\s*Co-Authored-By:') { continue }
            $lines += if ($b.Trim()) { "  $($b.TrimEnd())" } else { "" }
        }
    }
    while ($lines[-1] -eq "") { $lines = $lines[0..($lines.Count - 2)] }
    $lines += ""
}
if ($prev) { $lines += "**Full changelog**: https://github.com/$repo/compare/$prev...$Tag" }
$lines -join "`n" | Set-Content -Encoding utf8 $Out
