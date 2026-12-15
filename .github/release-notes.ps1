# Prints the text for a version's release page: its section of CHANGELOG.md, then how to install.
# Try it before publishing:  .github/release-notes.ps1 -Version 1.3.0
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'

$found = $false
$section = foreach ($line in Get-Content "$PSScriptRoot/../CHANGELOG.md" -Encoding utf8) {
    if ($line -match '^##\s+(\S+)') {
        if ($found) { break }
        $found = $Matches[1] -eq $Version
    }
    elseif ($found) { $line }
}
$notes = ($section -join "`n").Trim()
if (-not $notes) { throw "CHANGELOG.md has no notes for version $Version. Add a '## $Version' section, then publish again." }

@"
## What's new

$notes

## Install

**Download ``RollingVineStats-Setup.exe``** to install the app with a Start menu entry and automatic updates.
Windows may warn that the file is from an unknown publisher: click **More info &rarr; Run anyway**.

Already installed it with Setup? It updates itself.
"@
