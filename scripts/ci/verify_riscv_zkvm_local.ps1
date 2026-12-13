<#
.SYNOPSIS
Runs the non-funded Windows RISC-V and neo-zkvm local verification gates.

.DESCRIPTION
Mirrors scripts/ci/verify_riscv_zkvm_local.sh. Builds the real native libraries,
copies the RISC-V host beside its test assembly, supplies the two native-test
environment variables, and restores the caller's environment on exit.
It also stages the host library's dependent toolchain runtime DLLs from PATH and
proves the staged library loads before the .NET suites run.
The .NET commands use existing restore assets via --no-restore; this entry point
does not refresh NuGet dependencies.

This entry point does not run cargo prove, real-CPU SP1 proof generation,
Gateway recursive proving, live SDK conformance, or funded deployment tests.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = "",
    [string]$Configuration = "Release",
    [string]$CargoPath = "",
    [string]$DotnetPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $scriptDirectory = $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        try {
            $scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
        }
        catch {
            $scriptDirectory = ""
        }
    }
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        $scriptDirectory = (Get-Location).Path
    }
    $RepoRoot = (Resolve-Path -LiteralPath (Join-Path $scriptDirectory "..\..")).Path
}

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

function Assert-NativeLibraryLoads {
    param(
        [Parameter(Mandatory = $true)]
        [string]$LibraryPath
    )

    try {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class NeoNativeLoadProbe
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibraryExW(string fileName, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FreeLibrary(IntPtr module);
}
"@
    }
    catch {
        Write-Host "==> native load probe unavailable; the .NET suite still fails closed on an unloaded host"
        return
    }

    $handle = [NeoNativeLoadProbe]::LoadLibraryExW($LibraryPath, [IntPtr]::Zero, 0x00000008)
    if ($handle -eq [IntPtr]::Zero) {
        $code = [System.Runtime.InteropServices.Marshal]::GetLastWin32Error()
        throw (("The staged RISC-V host library did not load (win32 error {0}): {1}. " +
            "Place its dependent toolchain runtime DLLs, such as libunwind.dll, on PATH " +
            "or beside the library.") -f $code, $LibraryPath)
    }

    [NeoNativeLoadProbe]::FreeLibrary($handle) | Out-Null
    Write-Host "==> staged RISC-V host library loads"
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
    # tests/Directory.Build.props appends a runtime identifier to the output path on
    # Windows, so ask MSBuild where the assembly landed instead of assuming net10.0.
    $riscVTestBin = (& $DotnetPath msbuild $riscVProject -p:Configuration=$Configuration -p:NuGetAudit=false -nologo -getProperty:TargetDir | Out-String).Trim()
    $riscVTestAssembly = Join-Path $riscVTestBin "Neo.L2.Executor.RiscV.UnitTests.dll"
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($riscVTestBin) -or
        -not (Test-Path -LiteralPath $riscVTestAssembly -PathType Leaf)) {
        throw "The C# build did not produce $riscVTestAssembly."
    }
    Copy-Item -LiteralPath $riscVLibrary -Destination $riscVTestBin -Force
    $stagedRiscVLibrary = Join-Path $riscVTestBin (Split-Path -Leaf $riscVLibrary)

    # neo_riscv_host links against toolchain runtime DLLs that cargo does not emit
    # beside it. Stage the ones already on PATH and prove the library loads, so a
    # missing dependency fails here instead of as opaque RealNative test failures.
    foreach ($dependentName in @("libunwind.dll")) {
        if (Test-Path -LiteralPath (Join-Path $riscVTestBin $dependentName) -PathType Leaf) {
            continue
        }
        foreach ($pathEntry in ($env:PATH -split [IO.Path]::PathSeparator)) {
            if ([string]::IsNullOrWhiteSpace($pathEntry)) {
                continue
            }
            $candidate = Join-Path $pathEntry $dependentName
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                Copy-Item -LiteralPath $candidate -Destination $riscVTestBin -Force
                Write-Host "==> staged $dependentName from $pathEntry"
                break
            }
        }
    }

    Assert-NativeLibraryLoads -LibraryPath $stagedRiscVLibrary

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
