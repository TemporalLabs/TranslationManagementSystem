param(
    [Parameter(Mandatory = $true)]
    [string]$ProjectId,

    [string[]]$Languages = @('ar', 'ja', 'ko', 'ru', 'zh'),

    [string]$ApiBaseUrl = 'https://localhost:7055',

    [string]$Username = 'admin',

    [string]$Password = 'admin123'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

[System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$importScript = Join-Path $scriptDir 'import-flat-json.ps1'

if (-not (Test-Path -LiteralPath $importScript)) {
    throw "Import script not found: $importScript"
}

$loginBody = @{ username = $Username; password = $Password } | ConvertTo-Json
$token = (Invoke-RestMethod -Method Post -Uri ("{0}/api/auth/login" -f $ApiBaseUrl.TrimEnd('/')) -Body $loginBody -ContentType 'application/json').token

if ([string]::IsNullOrWhiteSpace($token)) {
    throw 'Login succeeded but no token was returned.'
}

$failed = @()
foreach ($lang in $Languages) {
    Write-Host "=== Re-import $lang ==="

    & $importScript `
        -ProjectId $ProjectId `
        -BearerToken $token `
        -ApiBaseUrl $ApiBaseUrl `
        -InputFilePath ("..\\flatJson\\{0}.flat.json" -f $lang) `
        -DelayMs 0 `
        -RetryCount 1 `
        -SkipTlsValidation

    if ($LASTEXITCODE -ne 0) {
        $failed += $lang
    }
}

if ($failed.Count -gt 0) {
    Write-Host ('FAILED_LANGS: ' + ($failed -join ', '))
    exit 1
}

Write-Host 'ALL_LANGS_IMPORTED_OK'
exit 0
