# Is a release needed? Compares HEAD with the previous release tag (v*), so the changes of pushes that
# made no release are counted with the next one. No release when every change is:
#   - documentation: a *.md file (README.md, ...) or anything under docs/ (none of it is shipped);
#   - a pure move or rename (same content, git status R100).
# Anything else, or no previous release, needs one. Prints "true" or "false"; in GitHub Actions also
# writes "release=true|false" to $env:GITHUB_OUTPUT. Needs the full history (fetch-depth: 0).

$prev = git describe --tags --abbrev=0 --match 'v*' HEAD 2>$null
$needed = -not $prev
$why = 'no previous release'
if ($prev) {
    $why = "only docs or moved files since $prev"
    foreach ($line in (git diff --name-status -M100% $prev HEAD)) {
        $f = $line -split "`t"
        if ($f[0] -eq 'R100') { continue }
        foreach ($path in $f[1..($f.Count - 1)]) {
            if ($path -notmatch '(^|/)[^/]+\.md$' -and $path -notmatch '^docs/') {
                $needed = $true
                $why = "$path changed since $prev"
                break
            }
        }
        if ($needed) { break }
    }
}

Write-Host "Release needed: $needed ($why)"
if ($env:GITHUB_OUTPUT) { "release=$($needed.ToString().ToLower())" >> $env:GITHUB_OUTPUT }
$needed.ToString().ToLower()
