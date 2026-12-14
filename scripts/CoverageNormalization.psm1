<#
.SYNOPSIS
    Path normalisation helpers shared by the coverage gate.

.DESCRIPTION
    These two functions used to live inline inside scripts/test-coverage.ps1's
    try block, which made them impossible to exercise without running the whole
    gate (a full solution build plus the entire test suite). That is precisely
    where the round-20 coverage undercount lived: Normalize-CoverageFile matched
    only "normalized ends with known", so Cobertura's short form
    ("Neo.L2.Sdk/Responses.cs" rather than "src/Neo.L2.Sdk/Responses.cs") stayed
    unnormalised, one file's lines split across two keys, and the fully covered
    copy was discarded in favour of an uncovered one — an 88.85% reading against
    a 90% threshold for code that was in fact 90.59% covered.

    Extracting them here makes the regression testable on its own.

    RepositoryRoot is now an explicit parameter. The previous implementation
    read the script-scope $repoRoot and additionally hardcoded the literal
    prefixes "mnt/d/Git/neo-n4/" and "D:/Git/neo-n4/", which are this
    development machine's paths baked into a CI gate: dead on every other
    checkout. The prefixes are derived from RepositoryRoot instead, so they are
    identical on this machine and correct everywhere else.

    One behaviour is deliberately stricter than before. The old implementation
    returned an empty string for a whitespace-only filename and for a bare
    repository root, and the caller skipped those classes — dropping their lines
    from the coverage denominator and quietly raising the reported percentage.
    Every such input now throws. The differential test asserts the tightening
    case by case rather than treating it as an equivalence.
#>

function Get-CoveragePathPrefix {
    <#
    .SYNOPSIS
        Every absolute-path prefix a Cobertura report may use for this checkout.

    .DESCRIPTION
        Returns the native prefix (D:/Git/neo-n4/ on Windows,
        home/runner/work/... on Linux — leading separators are stripped because
        callers trim them from the reported name first) plus, for drive-letter
        roots, the WSL form (mnt/d/Git/neo-n4/).
    #>
    param([Parameter(Mandatory = $true)][string]$RepositoryRoot)

    $native = ($RepositoryRoot -replace '\\', '/').TrimStart('/').TrimEnd('/')
    $prefixes = @("$native/")

    if ($native -match '^(?<drive>[A-Za-z]):/(?<rest>.*)$') {
        $prefixes += ("mnt/{0}/{1}/" -f $Matches.drive.ToLowerInvariant(), $Matches.rest.TrimEnd('/'))
    }

    return $prefixes
}

function Normalize-CoverageFile {
    <#
    .SYNOPSIS
        Map a Cobertura class filename onto the repository-relative source path.

    .DESCRIPTION
        Resolution order:
          1. strip a known absolute prefix (native or WSL form of RepositoryRoot);
          2. match against the known source files in BOTH directions — a report
             may carry the full relative path, or a short form that omits the
             leading source root — collapsing onto the repository-relative path
             when exactly one known file matches;
          3. fall back to a unique basename match;
          4. otherwise return the normalised input unchanged, which keeps an
             unknown path visible in the summary instead of silently merging it
             into an unrelated file.

        Ambiguity is never resolved by guessing: a step only collapses when it
        yields exactly one candidate.

        An empty or whitespace Name throws. The pre-extraction implementation
        reached Split-Path -Leaf with the empty string and failed there, so the
        gate was fail-closed on this input; returning early would let the caller
        skip the class and drop its lines from the denominator, quietly lowering
        the reported total. Failing loudly preserves that property with a
        message that names the actual problem.

        A Name that normalises to nothing (a bare repository root, or a path of
        only separators) throws for the same reason.
    #>
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Name,
        [Parameter(Mandatory = $true)][AllowNull()][AllowEmptyCollection()][string[]]$KnownFiles,
        [Parameter(Mandatory = $true)][string]$RepositoryRoot
    )

    if ([string]::IsNullOrWhiteSpace($Name)) {
        throw "Cobertura reported a class with an empty filename; refusing to drop its lines from the coverage denominator."
    }

    $normalized = ($Name -replace '\\', '/').TrimStart('/')
    if ([string]::IsNullOrWhiteSpace($normalized)) {
        throw "Cobertura reported the filename '$Name', which normalises to an empty path; refusing to drop its lines from the coverage denominator."
    }

    foreach ($prefix in (Get-CoveragePathPrefix -RepositoryRoot $RepositoryRoot)) {
        if ($normalized.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $stripped = $normalized.Substring($prefix.Length)
            if ([string]::IsNullOrWhiteSpace($stripped)) {
                throw "Cobertura reported the filename '$Name', which is the repository root rather than a source file; refusing to drop its lines from the coverage denominator."
            }
            return $stripped
        }
    }

    # Cobertura reports the same source file under more than one shape depending
    # on which assembly produced the report: an absolute path from one, a
    # repo-relative path from another, and sometimes a path that omits the
    # leading source root entirely ("Neo.L2.Sdk/Responses.cs" rather than
    # "src/Neo.L2.Sdk/Responses.cs"). Matching only "normalized ends with known"
    # left the short form unnormalised, which split one file's lines across two
    # keys and silently understated coverage. Matching both directions, still
    # requiring a unique hit, collapses them onto the repository-relative path.
    $matches = @($KnownFiles | Where-Object {
        $normalized.EndsWith("/" + $_, [System.StringComparison]::OrdinalIgnoreCase) -or
        $_.EndsWith("/" + $normalized, [System.StringComparison]::OrdinalIgnoreCase) -or
        [string]::Equals($normalized, $_, [System.StringComparison]::OrdinalIgnoreCase)
    })
    if ($matches.Count -eq 1) { return $matches[0] }

    $basename = Split-Path -Leaf $normalized
    $baseMatches = @($KnownFiles | Where-Object { (Split-Path -Leaf $_) -eq $basename })
    if ($baseMatches.Count -eq 1) { return $baseMatches[0] }

    return $normalized
}

function Test-InSourceRoots {
    <#
    .SYNOPSIS
        True when a repository-relative path sits under one of the given roots.
    #>
    param(
        [Parameter(Mandatory = $true)][string]$File,
        [Parameter(Mandatory = $true)][string[]]$Roots
    )

    foreach ($root in $Roots) {
        if ($File.StartsWith("$root/", [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
    }
    return $false
}

Export-ModuleMember -Function Get-CoveragePathPrefix, Normalize-CoverageFile, Test-InSourceRoots
