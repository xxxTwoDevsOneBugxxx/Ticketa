param(
    [switch]$Fix,
    [switch]$All,
    [switch]$NoIncremental
)

$ErrorActionPreference = "Stop"

$solution = Join-Path $PSScriptRoot "apps/server/TicketaSol.slnx"
$testProject = Join-Path $PSScriptRoot "apps/server/Ticketa.Tests/Ticketa.Tests.csproj"
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$results = @()

function Invoke-Step {
    param(
        [string]$Name,
        [scriptblock]$Action
    )

    Write-Host "`n==> $Name" -ForegroundColor Cyan
    $stepTimer = [System.Diagnostics.Stopwatch]::StartNew()
    & $Action
    $exitCode = $LASTEXITCODE
    $stepTimer.Stop()

    if ($exitCode -ne 0) {
        $script:results += [pscustomobject]@{
            Step     = $Name
            Status   = "FAIL"
            Duration = "{0:N1}s" -f $stepTimer.Elapsed.TotalSeconds
        }
        Write-Summary
        exit $exitCode
    }

    $script:results += [pscustomobject]@{
        Step     = $Name
        Status   = "PASS"
        Duration = "{0:N1}s" -f $stepTimer.Elapsed.TotalSeconds
    }
}

function Write-Summary {
    $stopwatch.Stop()
    Write-Host "`n--- Summary ---" -ForegroundColor Yellow
    $results | Format-Table -AutoSize
    Write-Host ("Total time: {0:N1}s" -f $stopwatch.Elapsed.TotalSeconds)
}

Invoke-Step "Restore & NuGet Audit" {
    dotnet restore $solution
}

Invoke-Step ($(if ($Fix) { "Format (fix)" } else { "Format check" })) {
    if ($Fix) {
        dotnet format whitespace $solution
    }
    else {
        dotnet format whitespace $solution --verify-no-changes
    }
}

Invoke-Step "Build & Static Analysis" {
    $buildArgs = @($solution, "--no-restore", "-p:TreatWarningsAsErrors=true", "-v", "minimal")
    if ($NoIncremental) {
        $buildArgs += "--no-incremental"
    }
    dotnet build @buildArgs
}

Invoke-Step ($(if ($All) { "Tests (all: unit + architecture + concurrency)" } else { "Tests (unit + architecture)" })) {
    $testArgs = @($testProject, "--no-build", "-v", "minimal")
    if (-not $All) {
        $testArgs += @("--filter", "FullyQualifiedName!~Concurrency")
    }
    dotnet test @testArgs
}

Write-Summary
exit 0
