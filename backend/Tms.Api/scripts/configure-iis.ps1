<#
.SYNOPSIS
    Configures IIS so the TMS background workers keep running when nobody is using the site.

.DESCRIPTION
    Tms.Api hosts two BackgroundServices in-process (TranslationJobWorker and
    ProjectAutoTranslateScheduler). With hostingModel="inprocess" they live inside w3wp.exe, so they
    only run while the app pool is running.

    Under stock IIS settings the app pool is shut down after 20 minutes with no HTTP traffic
    (processModel.idleTimeout) and recycled every 29 hours (recycling.periodicRestart.time).
    Overnight that means: no requests -> pool shuts down -> scheduler stops -> nothing is translated,
    and the missing-key count is unchanged in the morning.

    These settings live in applicationHost.config, NOT in the application's web.config, so they
    cannot be shipped with the app and must be applied to each server. This script is the record of
    what was applied, so it survives a server rebuild.

.PARAMETER AppPoolName
    Name of the application pool hosting Tms.Api. Find it with: appcmd list apppool

.PARAMETER SitePath
    IIS path of the application, e.g. "Default Web Site/tms". Find it with: appcmd list app

.PARAMETER DbPassword
    Value for the machine-level DB_PASSWORD environment variable. Optional.
    NOTE: this is required by the EXISTING configuration, not by this script's changes:
    appsettings.json sets DatabaseSettings:UseProductionConnection and :UseEnvironmentVariable to
    true, so Program.cs throws on startup unless the app pool identity can read DB_PASSWORD.

.EXAMPLE
    .\configure-iis.ps1 -AppPoolName "TmsAppPool" -SitePath "Default Web Site/tms"

.NOTES
    Run elevated. Re-runnable.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $AppPoolName,
    [Parameter(Mandatory = $true)] [string] $SitePath,
    [Parameter(Mandatory = $false)] [string] $DbPassword
)

$ErrorActionPreference = 'Stop'
Import-Module WebAdministration

Write-Host "Configuring IIS for app pool '$AppPoolName' and application '$SitePath'..." -ForegroundColor Cyan

if (-not (Test-Path "IIS:\AppPools\$AppPoolName")) {
    throw "App pool '$AppPoolName' not found. List them with: appcmd list apppool"
}

# 0. Application Initialization provides the preload/warm-up support used by web.config.
Write-Host "[0/8] Ensuring the IIS Application Initialization feature is installed..."
try {
    Enable-WindowsOptionalFeature -Online -FeatureName IIS-ApplicationInit -All -NoRestart | Out-Null
}
catch {
    Write-Warning "Could not enable IIS-ApplicationInit automatically: $($_.Exception.Message)"
    Write-Warning "Install it via Server Manager (Web Server > Application Development > Application Initialization)."
}

# 1. The overnight killer. Default is 20 minutes of no traffic, then the pool (and the workers) stop.
Write-Host "[1/8] processModel.idleTimeout = 00:00:00 (never idle out)"
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)

# 2. Start the pool with WAS instead of waiting for the first HTTP request.
Write-Host "[2/8] startMode = AlwaysRunning"
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name startMode -Value "AlwaysRunning"

# 3. Disable periodic recycling (default 1740 minutes) and any scheduled recycles. A recycle mid-job
#    is what leaves jobs stranded in Queued/Processing.
Write-Host "[3/8] Disabling periodic and scheduled recycling"
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.requests -Value 0
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.memory -Value 0
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.privateMemory -Value 0
Clear-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.schedule -ErrorAction SilentlyContinue

# 4. Exactly one worker process. A web garden would run two schedulers against one database, and the
#    job table has no claim/lease, so jobs would be double-processed.
Write-Host "[4/8] processModel.maxProcesses = 1 (no web garden)"
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.maxProcesses -Value 1

#    Recycling must not overlap either: by default IIS starts the new process before the old one has
#    stopped, and the new worker would re-queue the job the old one is still running.
Write-Host "      recycling.disallowOverlappingRotation = true (no two processes during a recycle)"
Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.disallowOverlappingRotation -Value $true

# 5. Preload, so AlwaysRunning actually initialises the managed app rather than just the pool.
Write-Host "[5/8] preloadEnabled = true"
if (Test-Path "IIS:\Sites\$SitePath") {
    Set-ItemProperty "IIS:\Sites\$SitePath" -Name preloadEnabled -Value $true
}
else {
    Write-Warning "Application '$SitePath' not found under IIS:\Sites. Set preloadEnabled manually. List apps with: appcmd list app"
}

# 6. IIS itself must return after a reboot.
Write-Host "[6/8] W3SVC and WAS start automatically"
Set-Service W3SVC -StartupType Automatic
Set-Service WAS -StartupType Automatic

# 7. DB_PASSWORD for the pool identity (required by the existing DatabaseSettings configuration).
if ($DbPassword) {
    Write-Host "[7/8] Setting machine-level DB_PASSWORD"
    [Environment]::SetEnvironmentVariable("DB_PASSWORD", $DbPassword, "Machine")
}
else {
    $existing = [Environment]::GetEnvironmentVariable("DB_PASSWORD", "Machine")
    if ([string]::IsNullOrWhiteSpace($existing)) {
        Write-Warning "[7/8] DB_PASSWORD is not set at machine level. Program.cs throws on startup without it (DatabaseSettings:UseEnvironmentVariable=true). Re-run with -DbPassword."
    }
    else {
        Write-Host "[7/8] DB_PASSWORD already set at machine level; leaving unchanged"
    }
}

Write-Host "[8/8] Restarting app pool"
Restart-WebAppPool $AppPoolName

Write-Host "`nResulting configuration:" -ForegroundColor Green
Get-ItemProperty "IIS:\AppPools\$AppPoolName" |
    Select-Object name,
        startMode,
        @{ n = "idleTimeout";     e = { $_.processModel.idleTimeout } },
        @{ n = "periodicRestart"; e = { $_.recycling.periodicRestart.time } },
        @{ n = "maxProcesses";    e = { $_.processModel.maxProcesses } },
        @{ n = "noOverlap";       e = { $_.recycling.disallowOverlappingRotation } } |
    Format-List

if (Test-Path "IIS:\Sites\$SitePath") {
    Get-ItemProperty "IIS:\Sites\$SitePath" -Name preloadEnabled | Format-List
}

Write-Host "Expected: startMode=AlwaysRunning, idleTimeout=00:00:00, periodicRestart=00:00:00, maxProcesses=1, noOverlap=True, preloadEnabled=True" -ForegroundColor Green
Write-Host "`nVerify the app is up:  Invoke-WebRequest https://localhost/api/health -UseBasicParsing" -ForegroundColor Cyan
Write-Host "Then confirm the scheduler ticks overnight via GET /api/automation/status (heartbeat gaps)." -ForegroundColor Cyan
