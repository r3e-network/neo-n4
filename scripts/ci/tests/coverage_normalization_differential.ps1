<#
.SYNOPSIS
    Differential self-test for scripts/CoverageNormalization.psm1.

.DESCRIPTION
    Replays the pre-extraction inline implementation (verbatim, including its
    hardcoded "mnt/d/Git/neo-n4/" / "D:/Git/neo-n4/" prefixes) against the
    extracted module over a matrix of Cobertura filename shapes.

    A refactor that changes normalisation behaviour would silently move the
    coverage number, and the gate's 90% threshold sits close enough to the real
    90.59% that drift in either direction matters. This asserts equivalence
    rather than restating expectations by hand.

    One intentional divergence is asserted explicitly rather than papered over:
    the old implementation returned a whitespace-only name unchanged, which the
    caller then skipped — dropping that class's lines from the coverage
    denominator. The module now throws instead. See the `whitespace` row.

    Emits one JSON document on stdout; the Python harness asserts on it.
#>

param(
    [Parameter(Mandatory = $true)][string]$ModulePath,
    [Parameter(Mandatory = $true)][string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'
Import-Module $ModulePath -Force -DisableNameChecking

# --- pre-extraction implementation, reproduced verbatim ---------------------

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

function Invoke-Capture {
    param([scriptblock]$Action)

    try {
        return [pscustomobject]@{ value = [string](& $Action); error = $null }
    }
    catch {
        return [pscustomobject]@{ value = $null; error = $_.Exception.Message }
    }
}

# --- matrix -----------------------------------------------------------------

$knownFiles = @(
    'src/Neo.L2.Sdk/Responses.cs',
    'src/Neo.L2.Batch/BatchBuilder.cs',
    'tools/Neo.Stack.Cli/Program.cs',
    'samples/executors/Sample.CounterChainExecutor/Executor.cs'
)

$cases = @(
    # absolute, native separator styles
    @{ name = 'D:\Git\neo-n4\src\Neo.L2.Sdk\Responses.cs'; kind = 'equivalent' }
    @{ name = 'D:/Git/neo-n4/src/Neo.L2.Sdk/Responses.cs'; kind = 'equivalent' }
    @{ name = 'd:/git/neo-n4/src/Neo.L2.Sdk/Responses.cs'; kind = 'equivalent' }
    # WSL view of the same checkout
    @{ name = '/mnt/d/Git/neo-n4/src/Neo.L2.Batch/BatchBuilder.cs'; kind = 'equivalent' }
    @{ name = 'mnt/d/Git/neo-n4/tools/Neo.Stack.Cli/Program.cs'; kind = 'equivalent' }
    # repository-relative
    @{ name = 'src/Neo.L2.Sdk/Responses.cs'; kind = 'equivalent' }
    @{ name = 'tools/Neo.Stack.Cli/Program.cs'; kind = 'equivalent' }
    # short form omitting the source root — the round-20 regression
    @{ name = 'Neo.L2.Sdk/Responses.cs'; kind = 'equivalent' }
    @{ name = 'Neo.L2.Batch/BatchBuilder.cs'; kind = 'equivalent' }
    # basename-only
    @{ name = 'Program.cs'; kind = 'equivalent' }
    @{ name = 'Responses.cs'; kind = 'equivalent' }
    # unknown / ambiguous
    @{ name = 'src/Neo.L2.Unknown/Missing.cs'; kind = 'equivalent' }
    @{ name = 'Missing.cs'; kind = 'equivalent' }
    @{ name = 'Some/Deep/Path/Program.cs'; kind = 'equivalent' }
    # empty — both implementations must fail closed
    @{ name = ''; kind = 'both-error' }
    # whitespace — documented intentional divergence
    @{ name = '   '; kind = 'whitespace' }
    # repository root / separator-only — documented intentional divergence
    @{ name = 'D:/Git/neo-n4/'; kind = 'root-only' }
    @{ name = '/'; kind = 'root-only' }
    @{ name = '///'; kind = 'root-only' }
)

$rows = @()
foreach ($case in $cases) {
    $old = Invoke-Capture { Old-NormalizeCoverageFile -name $case.name -knownFiles $knownFiles -repoRootPath $RepositoryRoot }
    $new = Invoke-Capture { Normalize-CoverageFile -Name $case.name -KnownFiles $knownFiles -RepositoryRoot $RepositoryRoot }
    $rows += [pscustomobject]@{
        name     = $case.name
        kind     = $case.kind
        oldValue = $old.value
        oldError = $old.error
        newValue = $new.value
        newError = $new.error
        same     = ([string]::Equals($old.value, $new.value, [System.StringComparison]::Ordinal) -and
                    [string]::Equals($old.error, $new.error, [System.StringComparison]::Ordinal))
    }
}

$rootTests = @(
    @{ file = 'src/Neo.L2.Sdk/Responses.cs'; expected = $true }
    @{ file = 'samples/executors/Sample.CounterChainExecutor/Executor.cs'; expected = $true }
    @{ file = 'tools/Neo.Stack.Cli/Program.cs'; expected = $false }
    @{ file = 'srcfoo/Bar.cs'; expected = $false }
    @{ file = 'src'; expected = $false }
)
$gateRoots = @('src', 'samples/executors')
$rootRows = @()
foreach ($case in $rootTests) {
    $actual = Test-InSourceRoots -File $case.file -Roots $gateRoots
    $rootRows += [pscustomobject]@{
        file     = $case.file
        expected = $case.expected
        actual   = $actual
        same     = ($actual -eq $case.expected)
    }
}

$prefixRows = @()
foreach ($candidate in @('D:\Git\neo-n4', 'D:/Git/neo-n4', '/home/runner/work/neo-n4/neo-n4')) {
    $prefixRows += [pscustomobject]@{
        root     = $candidate
        prefixes = @(Get-CoveragePathPrefix -RepositoryRoot $candidate)
    }
}

[pscustomobject]@{
    normalize = $rows
    roots     = $rootRows
    prefixes  = $prefixRows
} | ConvertTo-Json -Depth 6 -Compress
