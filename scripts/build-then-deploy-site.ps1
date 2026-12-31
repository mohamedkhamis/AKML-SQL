#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Builds the release installer with tests skipped, then deploys it to the IIS site.
.DESCRIPTION
    Entry point for the "AKML 3 - Build then Deploy Site" desktop shortcut.
    Use -WhatIf to check the script paths and preview the operation.
#>
[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$buildScript = (Get-Item -LiteralPath (Join-Path $repoRoot 'doc\Deploy-Build-Release.ps1')).FullName
$deployScript = (Get-Item -LiteralPath (Join-Path $PSScriptRoot 'deploy-site-iis.ps1')).FullName
$installerPath = Join-Path $repoRoot 'src\AkmlSql.Installer\Output\AKMLSQLSetup.exe'

if (-not $PSCmdlet.ShouldProcess($repoRoot, "Run $buildScript -SkipTests, verify the new installer, then run $deployScript")) {
    return
}

$mutex = [System.Threading.Mutex]::new($false, 'Global\AKML-SQL-Build-Then-Deploy-Site')
$locked = $false
$transcribing = $false
$locationPushed = $false
try {
    try { $locked = $mutex.WaitOne(0) }
    catch [System.Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'A build and site deployment is already running.' }

    Push-Location -LiteralPath $repoRoot
    $locationPushed = $true
    $logDir = Join-Path $repoRoot 'artifacts\build-then-deploy'
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null
    $logPath = Join-Path $logDir ('build-then-deploy-{0}-{1}.log' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $PID)
    Start-Transcript -LiteralPath $logPath | Out-Null
    $transcribing = $true
    Write-Host "Build and deployment log: $logPath"

    $startedUtc = [DateTime]::UtcNow
    & $buildScript -SkipTests
    if ($LASTEXITCODE -ne 0) { throw "Release build failed (exit $LASTEXITCODE)." }

    $installer = Get-Item -LiteralPath $installerPath
    if ($installer.Length -eq 0 -or $installer.LastWriteTimeUtc -lt $startedUtc) {
        throw "The build did not produce a fresh installer at $installerPath."
    }
    $version = $null
    if (-not [version]::TryParse($installer.VersionInfo.FileVersion, [ref]$version)) {
        throw "The installer has no valid file version: $installerPath"
    }

    Write-Host "Deploying installer $version to IIS."
    & $deployScript -RepoRoot $repoRoot -ReleaseExe $installer.FullName
    if ($LASTEXITCODE -ne 0) { throw "Site deployment failed (exit $LASTEXITCODE)." }
    Write-Host "Build and site deployment completed for $version."
}
catch {
    Write-Error -ErrorRecord $_ -ErrorAction Continue
    exit 1
}
finally {
    if ($transcribing) { Stop-Transcript | Out-Null }
    if ($locationPushed) { Pop-Location }
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
