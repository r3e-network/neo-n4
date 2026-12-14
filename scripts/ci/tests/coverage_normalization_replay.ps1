<#
.SYNOPSIS
    Replay real Cobertura artifacts through both normalisers and compare.

.DESCRIPTION
    The synthetic matrix in coverage_normalization_differential.ps1 pins the
    shapes we thought of. This replays the actual coverage artifacts produced by
    a full run — every class, every line, every file — through the
    pre-extraction implementation and the extracted module, and compares the
    resulting line maps.

    A refactor that changes even one file's key would move the coverage number,
    and the gate's 90% threshold sits close to the real 90.59%.

    Read-only: it parses existing XML and writes nothing.
#>

param(
    [Parameter(Mandatory = $true)][string]$ModulePath,
    [Parameter(Mandatory = $true)][string]$RepositoryRoot,
    [Parameter(Mandatory = $true)][string]$CoverageDirectory
)

$ErrorActionPreference = 'Stop'
Import-Module $ModulePath -Force -DisableNameChecking

function Old-NormalizeCoverageFile {
    param([string]$name, [string[]]$knownFiles, [string]$repoRootPath)

    $normalized = ($name -replace "\\", "/").TrimStart("/")
    $repoPrefix = ($repoRootPath -replace "\\", "/").TrimStart("/").TrimEnd("/") + "/"
    if ($normalized.StartsWith($repoPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $normalized.Substring($repoPrefix.Length)
    }
    foreach ($prefix in @("mnt/d/Git/neo-n4/", "D:/Git/neo-n4/")) {
        if ($normalized.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $normalized.Substring($prefix.Length)
        }
    }

    $matches = @($knownFiles | Where-Object {
        $normalized.EndsWith("/" + $_, [System.StringComparison]::OrdinalIgnoreCase) -or
        $_.EndsWith("/" + $normalized, [System.StringComparison]::OrdinalIgnoreCase) -or
        [string]::Equals($normalized, $_, [System.StringComparison]::OrdinalIgnoreCase)
    })
    if ($matches.Count -eq 1) { return $matches[0] }

    $basename = Split-Path -Leaf $normalized
    $baseMatches = @($knownFiles | Where-Object { (Split-Path -Leaf $_) -eq $basename })
    if ($baseMatches.Count -eq 1) { return $baseMatches[0] }

    return $normalized
}

$repoRoot = (Resolve-Path $RepositoryRoot).Path
$sourceRoots = @("src", "tools", "samples/executors")
$actualFiles = foreach ($sourceRoot in $sourceRoots) {
    $full = Join-Path $repoRoot $sourceRoot
    if (Test-Path -LiteralPath $full) {
        Get-ChildItem -Path $full -Recurse -Filter *.cs -File |
            Where-Object { $_.FullName -notmatch "[\\/](bin|obj)[\\/]" } |
            ForEach-Object { $_.FullName.Substring($repoRoot.Length + 1) -replace "\\", "/" }
    }
}
$actualFiles = @($actualFiles)

$coverageFiles = @(Get-ChildItem -Path $CoverageDirectory -Recurse -Filter coverage.cobertura.xml)
if ($coverageFiles.Count -eq 0) {
    throw "no coverage.cobertura.xml under $CoverageDirectory"
}

$oldMap = @{}
$newMap = @{}
$classCount = 0
$emptyNames = 0

foreach ($coverageFile in $coverageFiles) {
    [xml]$xml = Get-Content -Path $coverageFile.FullName -Raw
    foreach ($class in $xml.coverage.packages.package.classes.class) {
        $classCount++
        $raw = [string]$class.filename
        if ([string]::IsNullOrWhiteSpace($raw)) { $emptyNames++ }

        $oldName = Old-NormalizeCoverageFile -name $raw -knownFiles $actualFiles -repoRootPath $repoRoot
        $newName = Normalize-CoverageFile -Name $raw -KnownFiles $actualFiles -RepositoryRoot $repoRoot

        foreach ($line in $class.lines.line) {
            $oldKey = "${oldName}:$($line.number)"
            $newKey = "${newName}:$($line.number)"
            $hits = [int]$line.hits

            if (-not $oldMap.ContainsKey($oldKey) -or $hits -gt $oldMap[$oldKey]) { $oldMap[$oldKey] = $hits }
            if (-not $newMap.ContainsKey($newKey) -or $hits -gt $newMap[$newKey]) { $newMap[$newKey] = $hits }
        }
    }
}

$oldKeys = @($oldMap.Keys | Sort-Object)
$newKeys = @($newMap.Keys | Sort-Object)
$onlyOld = @($oldKeys | Where-Object { -not $newMap.ContainsKey($_) })
$onlyNew = @($newKeys | Where-Object { -not $oldMap.ContainsKey($_) })
$hitMismatches = @($oldKeys | Where-Object {
    $newMap.ContainsKey($_) -and $oldMap[$_] -ne $newMap[$_]
})

function Measure-Coverage([hashtable]$map, [string[]]$roots) {
    $records = @()
    foreach ($key in $map.Keys) {
        $file = $key.Substring(0, $key.LastIndexOf(':'))
        $inRoots = $false
        foreach ($root in $roots) {
            if ($file.StartsWith("$root/", [System.StringComparison]::OrdinalIgnoreCase)) { $inRoots = $true }
        }
        if ($inRoots) { $records += $map[$key] }
    }
    $total = $records.Count
    $covered = @($records | Where-Object { $_ -gt 0 }).Count
    $percent = if ($total -eq 0) { 0 } else { [math]::Round(100.0 * $covered / $total, 2) }
    return [pscustomobject]@{ covered = $covered; total = $total; percent = $percent }
}

$gateRoots = @("src", "samples/executors")
$oldGate = Measure-Coverage $oldMap $gateRoots
$newGate = Measure-Coverage $newMap $gateRoots

[pscustomobject]@{
    coberturaFiles   = $coverageFiles.Count
    classes          = $classCount
    emptyClassNames  = $emptyNames
    knownSourceFiles = $actualFiles.Count
    oldKeys          = $oldKeys.Count
    newKeys          = $newKeys.Count
    onlyOld          = @($onlyOld | Select-Object -First 20)
    onlyNew          = @($onlyNew | Select-Object -First 20)
    hitMismatches    = @($hitMismatches | Select-Object -First 20)
    oldGate          = $oldGate
    newGate          = $newGate
    identical        = ($onlyOld.Count -eq 0 -and $onlyNew.Count -eq 0 -and $hitMismatches.Count -eq 0)
} | ConvertTo-Json -Depth 6 -Compress
