<#
.SYNOPSIS
    Registers a scheduled task that pings /api/health every few minutes.

.DESCRIPTION
    Belt-and-braces companion to configure-iis.ps1. Even with AlwaysRunning and idleTimeout=0, a pool
    crash or a later deployment that resets app pool settings would silently stop the background
    workers again. A periodic request guarantees the pool is started regardless of IIS config drift.

    Cost is one GET per interval. It does not replace configure-iis.ps1 - it covers its failure modes.

.EXAMPLE
    .\install-keepalive-task.ps1 -HealthUrl "https://localhost/api/health"

.NOTES
    Run elevated.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)] [string] $HealthUrl = "https://localhost/api/health",
    [Parameter(Mandatory = $false)] [int]    $IntervalMinutes = 5,
    [Parameter(Mandatory = $false)] [string] $TaskName = "TMS-KeepAlive"
)

$ErrorActionPreference = 'Stop'

# -SkipCertificateCheck is not available on Windows PowerShell 5.1, so trust-all is set inline for
# the localhost self-signed certificate case. Failures are swallowed: this task must never alert.
$command = @"
try {
    [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { `$true }
    Invoke-WebRequest -Uri '$HealthUrl' -UseBasicParsing -TimeoutSec 30 | Out-Null
} catch { }
"@

$action = New-ScheduledTaskAction -Execute "powershell.exe" `
    -Argument "-NoProfile -NonInteractive -WindowStyle Hidden -Command `"$command`""

$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date) `
    -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)

$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -StartWhenAvailable -MultipleInstances IgnoreNew

if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
    Write-Host "Removing existing task '$TaskName'..."
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
}

Register-ScheduledTask -TaskName $TaskName `
    -Action $action -Trigger $trigger -Settings $settings `
    -User "SYSTEM" -RunLevel Highest `
    -Description "Keeps the TMS IIS app pool warm so the translation background workers keep running." | Out-Null

Write-Host "Registered '$TaskName': GET $HealthUrl every $IntervalMinutes minute(s)." -ForegroundColor Green
Write-Host "Inspect with: Get-ScheduledTask -TaskName $TaskName | Get-ScheduledTaskInfo" -ForegroundColor Cyan
