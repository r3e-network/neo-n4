<#
.SYNOPSIS
Runs the non-funded Windows RISC-V and neo-zkvm local verification gates.

.DESCRIPTION
Mirrors scripts/ci/verify_riscv_zkvm_local.sh. Builds the real native libraries,
copies the RISC-V host beside its test assembly, supplies the two native-test
environment variables, and restores the caller's environment on exit.
The .NET commands use existing restore assets via --no-restore; this entry point
does not refresh NuGet dependencies.

This entry point does not run cargo prove, real-CPU SP1 proof generation,
Gateway recursive proving, live SDK conformance, or funded deployment tests.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$Configuration = "Release",
    [string]$CargoPath = "",
    [string]$DotnetPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
        [System.Runtime.InteropServices.OSPlatform]::Windows)) {
    throw "This entry point targets Windows native binaries. Use verify_riscv_zkvm_local.sh on Linux or macOS."
}
if ([string]::IsNullOrWhiteSpace($Configuration)) {
    throw "-Configuration must not be empty."
}

function Resolve-Tool {
    param(
        [string]$ExplicitPath,
        [string]$CommandName,
        [string[]]$FallbackPaths
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (Test-Path -LiteralPath $ExplicitPath -PathType Leaf) {
            return (Resolve-Path -LiteralPath $ExplicitPath).Path
        }
        $explicitCommand = Get-Command $ExplicitPath -ErrorAction SilentlyContinue
        if ($null -ne $explicitCommand) {
            return $explicitCommand.Source
        }
        throw "Requested tool was not found: $ExplicitPath"
    }

    $command = Get-Command $CommandName -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }
    foreach ($fallback in $FallbackPaths) {
        if (Test-Path -LiteralPath $fallback -PathType Leaf) {
            return (Resolve-Path -LiteralPath $fallback).Path
        }
    }
    throw "Required tool '$CommandName' was not found on PATH or in its standard user location."
}

function Invoke-Native {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$Arguments
    )

    Write-Host "==> $Name"
    $oldErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        & $FilePath @Arguments
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $oldErrorActionPreference
    }
    if ($exitCode -ne 0) {
        throw "Step '$Name' failed with exit code $exitCode."
    }
}

$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot "Neo.L2.sln") -PathType Leaf)) {
    throw "-RepoRoot does not contain Neo.L2.sln: $RepoRoot"
}

$cargoFallback = Join-Path $HOME ".cargo\bin\cargo.exe"
$programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
if ([string]::IsNullOrWhiteSpace($programFiles)) {
    $programFiles = $env:ProgramFiles
}
$dotnetFallbacks = @()
if (-not [string]::IsNullOrWhiteSpace($programFiles)) {
    $dotnetFallbacks += Join-Path $programFiles "dotnet\dotnet.exe"
}
$CargoPath = Resolve-Tool -ExplicitPath $CargoPath -CommandName "cargo" -FallbackPaths @($cargoFallback)
$DotnetPath = Resolve-Tool -ExplicitPath $DotnetPath -CommandName "dotnet" -FallbackPaths $dotnetFallbacks

$riscVManifest = Join-Path $RepoRoot "external\neo-riscv-vm\Cargo.toml"
$neoVmManifest = Join-Path $RepoRoot "external\neo-vm-rs\Cargo.toml"
$neoZkvmManifest = Join-Path $RepoRoot "external\neo-zkvm\Cargo.toml"
$executor = Join-Path $RepoRoot "target\release\neo-zkvm-executor.exe"
$riscVLibrary = Join-Path $RepoRoot "external\neo-riscv-vm\target\release\neo_riscv_host.dll"
$riscVProject = Join-Path $RepoRoot "tests\Neo.L2.Executor.RiscV.UnitTests\Neo.L2.Executor.RiscV.UnitTests.csproj"
$executorProject = Join-Path $RepoRoot "tests\Neo.L2.Executor.UnitTests\Neo.L2.Executor.UnitTests.csproj"
$provingProject = Join-Path $RepoRoot "tests\Neo.L2.Proving.UnitTests\Neo.L2.Proving.UnitTests.csproj"
$settlementProject = Join-Path $RepoRoot "tests\Neo.Plugins.L2Settlement.UnitTests\Neo.Plugins.L2Settlement.UnitTests.csproj"
$riscVTestBin = Join-Path $RepoRoot "tests\Neo.L2.Executor.RiscV.UnitTests\bin\$Configuration\net10.0"

$previousPath = [Environment]::GetEnvironmentVariable("PATH", "Process")
$previousRiscVTests = [Environment]::GetEnvironmentVariable("NEO_RISCV_NATIVE_TESTS", "Process")
$previousExecutor = [Environment]::GetEnvironmentVariable("NEO_ZKVM_EXECUTOR", "Process")

Push-Location $RepoRoot
try {
    $toolDirectories = @(
        (Split-Path -Parent $CargoPath),
        (Split-Path -Parent $DotnetPath)
    ) | Select-Object -Unique
    [Environment]::SetEnvironmentVariable(
        "PATH",
        (($toolDirectories + $previousPath) -join [IO.Path]::PathSeparator),
        "Process")

    Invoke-Native -Name "neo-execution-core tests" -FilePath $CargoPath -Arguments @(
        "test", "-p", "neo-execution-core", "--release", "--locked")
    Invoke-Native -Name "neo-zkvm-guest host tests" -FilePath $CargoPath -Arguments @(
        "test", "-p", "neo-zkvm-guest", "--release", "--locked")
    Invoke-Native -Name "neo-vm-rs tests" -FilePath $CargoPath -Arguments @(
        "test", "--manifest-path", $neoVmManifest, "--release", "--locked")
    Invoke-Native -Name "external neo-zkvm cargo check" -FilePath $CargoPath -Arguments @(
        "check", "--manifest-path", $neoZkvmManifest, "--locked")

    Invoke-Native -Name "neo-riscv-host build" -FilePath $CargoPath -Arguments @(
        "build", "--release", "--locked", "-p", "neo-riscv-host", "--manifest-path", $riscVManifest)
    Invoke-Native -Name "neo-riscv-host tests" -FilePath $CargoPath -Arguments @(
        "test", "--release", "--locked", "-p", "neo-riscv-host", "--manifest-path", $riscVManifest)
    Invoke-Native -Name "neo-zkvm-executor release build" -FilePath $CargoPath -Arguments @(
        "build", "--release", "--locked", "-p", "neo-zkvm-guest", "--bin", "neo-zkvm-executor")

    if (-not (Test-Path -LiteralPath $executor -PathType Leaf)) {
        throw "The release build did not produce $executor."
    }
    if (-not (Test-Path -LiteralPath $riscVLibrary -PathType Leaf)) {
        throw "The release build did not produce $riscVLibrary."
    }

    Invoke-Native -Name "C# RISC-V test build" -FilePath $DotnetPath -Arguments @(
        "build", $riscVProject, "-c", $Configuration, "--no-restore", "-p:NuGetAudit=false", "--nologo")
    if (-not (Test-Path -LiteralPath $riscVTestBin -PathType Container)) {
        throw "The C# build did not produce $riscVTestBin."
    }
    Copy-Item -LiteralPath $riscVLibrary -Destination $riscVTestBin -Force

    [Environment]::SetEnvironmentVariable("NEO_RISCV_NATIVE_TESTS", "1", "Process")
    [Environment]::SetEnvironmentVariable("NEO_ZKVM_EXECUTOR", $executor, "Process")

    Invoke-Native -Name "C# RISC-V RealNative suite" -FilePath $DotnetPath -Arguments @(
        "test", $riscVProject, "-c", $Configuration, "--no-build", "--no-restore",
        "-p:NuGetAudit=false", "--nologo")
    Invoke-Native -Name "C# SP1 stateful and executor boundary" -FilePath $DotnetPath -Arguments @(
        "test", $executorProject, "-c", $Configuration, "--no-restore", "-p:NuGetAudit=false", "--nologo",
        "--filter", "FullyQualifiedName~Sp1Stateful|FullyQualifiedName~RealNativeExecutor")
    Invoke-Native -Name "C# SP1 and RISC-V proving seams" -FilePath $DotnetPath -Arguments @(
        "test", $provingProject, "-c", $Configuration, "--no-restore", "-p:NuGetAudit=false", "--nologo",
        "--filter", "FullyQualifiedName~Sp1|FullyQualifiedName~RiscV")
    Invoke-Native -Name "C# SP1 settlement stack" -FilePath $DotnetPath -Arguments @(
        "test", $settlementProject, "-c", $Configuration, "--no-restore", "-p:NuGetAudit=false", "--nologo",
        "--filter", "FullyQualifiedName~Sp1Settlement")

    $executorHash = (Get-FileHash -LiteralPath $executor -Algorithm SHA256).Hash.ToLowerInvariant()
    $riscVHash = (Get-FileHash -LiteralPath $riscVLibrary -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ""
    Write-Host "Local Windows RISC-V + neo-zkvm gates: OK"
    Write-Host "  executor sha256: $executorHash"
    Write-Host "  riscv sha256:    $riscVHash"
    Write-Host "Not covered: cargo prove, real-CPU SP1 proofs, Gateway recursive proofs, live SDK nodes, or funded deployments."
}
finally {
    [Environment]::SetEnvironmentVariable("PATH", $previousPath, "Process")
    [Environment]::SetEnvironmentVariable("NEO_RISCV_NATIVE_TESTS", $previousRiscVTests, "Process")
    [Environment]::SetEnvironmentVariable("NEO_ZKVM_EXECUTOR", $previousExecutor, "Process")
    Pop-Location
}
