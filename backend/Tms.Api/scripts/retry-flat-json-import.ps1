param(
    [Parameter(Mandatory = $true)]
    [string]$ProjectId,

    [Parameter(Mandatory = $true)]
    [string]$BearerToken,

    [string]$ApiBaseUrl = "https://localhost:7055",
    [string]$InputDirectory = "../flatJson",
    [string[]]$Languages = @("de", "es", "fr", "pt"),
    [string]$FailedKeysFile = "",
    [int]$DelayMs = 75,
    [int]$RetryCount = 2,
    [int]$WarnValueLength = 4000,
    [string]$FailureOutputPath = "./failed-entries.json",
    [switch]$SkipTlsValidation,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ($SkipTlsValidation) {
    [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
}

$script:TotalRetried = 0
$script:TotalSuccess = 0
$script:TotalFailed = 0
$script:TotalSkipped = 0
$script:TotalConflicts = 0

$failedEntries = New-Object System.Collections.Generic.List[object]
$errorTypeCounts = @{}

function Get-LanguageCodeFromFile {
    param([string]$FileName)

    if ($FileName -match '^([a-z]{2,3}(?:-[A-Za-z0-9]+)?)\.flat\.json$') {
        return $matches[1].ToLowerInvariant()
    }

    return $null
}

function Write-SuccessLine {
    param([string]$Lang, [string]$Key)
    Write-Host ("SUCCESS: [{0}] {1}" -f $Lang, $Key) -ForegroundColor Green
}

function Write-FailureLine {
    param(
        [string]$Lang,
        [string]$Key,
        [int]$ValueLength,
        [string]$Status,
        [string]$ErrorMessage
    )

    Write-Host ("FAILED: [{0}] {1} | {2} | {3} | valueLength={4}" -f $Lang, $Key, $Status, $ErrorMessage, $ValueLength) -ForegroundColor Red
}

function Write-ConflictLine {
    param([string]$Lang, [string]$Key)
    Write-Host ("CONFLICT: [{0}] {1}" -f $Lang, $Key) -ForegroundColor Yellow
}

function Get-ErrorType {
    param([int]$StatusCode, [string]$ErrorMessage)

    if ($StatusCode -eq 400) {
        return "validation"
    }

    if ($StatusCode -eq 401 -or $StatusCode -eq 403) {
        return "auth"
    }

    if ($StatusCode -eq 404) {
        return "not_found"
    }

    if ($StatusCode -ge 500) {
        return "server"
    }

    if ($ErrorMessage -match "timeout") {
        return "timeout"
    }

    return "other"
}

function Invoke-TranslationUpsert {
    param(
        [string]$Endpoint,
        [hashtable]$Headers,
        [hashtable]$Body,
        [int]$MaxRetries,
        [switch]$DryRunMode
    )

    if ($DryRunMode) {
        return @{ Status = "DryRun"; StatusCode = 0; Error = "" }
    }

    $attempt = 0
    while ($true) {
        $attempt++

        try {
            Invoke-RestMethod -Method Post -Uri $Endpoint -Headers $Headers -Body ($Body | ConvertTo-Json -Compress) -ContentType "application/json" | Out-Null
            return @{ Status = "Success"; StatusCode = 200; Error = "" }
        }
        catch {
            $statusCode = 0
            $responseText = ""

            if ($_.Exception.Response -and $_.Exception.Response.StatusCode) {
                $statusCode = [int]$_.Exception.Response.StatusCode
            }

            if ($_.ErrorDetails -and $_.ErrorDetails.Message) {
                $responseText = $_.ErrorDetails.Message
            }
            elseif ($_.Exception.Message) {
                $responseText = $_.Exception.Message
            }

            if ($statusCode -eq 409) {
                return @{ Status = "Conflict"; StatusCode = 409; Error = $responseText }
            }

            if ($attempt -le $MaxRetries) {
                Start-Sleep -Milliseconds 200
                continue
            }

            return @{ Status = "Failed"; StatusCode = $statusCode; Error = $responseText }
        }
    }
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$resolvedInputDir = Resolve-Path (Join-Path $scriptDir $InputDirectory)
$apiEndpoint = "$($ApiBaseUrl.TrimEnd('/'))/api/translations"
$resolvedFailureOutputPath = Join-Path $scriptDir $FailureOutputPath

$headers = @{
    Authorization = "Bearer $BearerToken"
    Accept = "application/json"
}

$languageSet = @{}
foreach ($lang in $Languages) {
    foreach ($candidate in ([string]$lang).Split(',', [System.StringSplitOptions]::RemoveEmptyEntries)) {
        if (-not [string]::IsNullOrWhiteSpace($candidate)) {
            $languageSet[$candidate.Trim().ToLowerInvariant()] = $true
        }
    }
}

if ($languageSet.Count -eq 0) {
    throw "No languages were provided."
}

$targetKeysByLanguage = @{}
$useTargetKeyFilter = -not [string]::IsNullOrWhiteSpace($FailedKeysFile)
if (-not [string]::IsNullOrWhiteSpace($FailedKeysFile)) {
    $resolvedFailedKeysFile = Resolve-Path (Join-Path $scriptDir $FailedKeysFile)
    $failedList = Get-Content -Path $resolvedFailedKeysFile -Raw | ConvertFrom-Json

    foreach ($entry in $failedList) {
        if (-not $entry.languageCode -or -not $entry.key) {
            continue
        }

        $lang = [string]$entry.languageCode
        $key = [string]$entry.key

        $normalizedLang = $lang.Trim().ToLowerInvariant()
        if (-not $languageSet.ContainsKey($normalizedLang)) {
            continue
        }

        if (-not $targetKeysByLanguage.ContainsKey($normalizedLang)) {
            $targetKeysByLanguage[$normalizedLang] = New-Object System.Collections.Generic.HashSet[string]
        }

        [void]$targetKeysByLanguage[$normalizedLang].Add($key)
    }
}

$allFiles = Get-ChildItem -Path $resolvedInputDir -Filter "*.flat.json" | Sort-Object Name
if (-not $allFiles -or $allFiles.Count -eq 0) {
    throw "No *.flat.json files found in '$resolvedInputDir'."
}

$orderedFiles = @()
foreach ($file in $allFiles) {
    $lang = Get-LanguageCodeFromFile -FileName $file.Name
    if ($null -ne $lang -and $languageSet.ContainsKey($lang)) {
        $orderedFiles += $file
    }
}

if ($orderedFiles.Count -eq 0) {
    throw "No matching language files found for: $($languageSet.Keys -join ', ')"
}

Write-Host "[INFO] Input directory: $resolvedInputDir"
Write-Host "[INFO] API endpoint: $apiEndpoint"
Write-Host "[INFO] Languages: $($languageSet.Keys -join ', ')"
Write-Host "[INFO] Files selected: $($orderedFiles.Name -join ', ')"

$summaryByLanguage = @{}

foreach ($file in $orderedFiles) {
    $languageCode = Get-LanguageCodeFromFile -FileName $file.Name
    if (-not $languageCode) {
        continue
    }

    if ($useTargetKeyFilter -and -not $targetKeysByLanguage.ContainsKey($languageCode)) {
        continue
    }

    $summaryByLanguage[$languageCode] = @{
        retried = 0
        success = 0
        conflicts = 0
        skipped = 0
        failed = 0
    }

    Write-Host ""
    Write-Host ("[INFO] Processing language {0} from file {1}" -f $languageCode, $file.Name)

    $jsonRaw = Get-Content -Path $file.FullName -Raw
    $jsonObject = $jsonRaw | ConvertFrom-Json
    $properties = @($jsonObject.PSObject.Properties)

    $totalProps = $properties.Length
    $current = 0

    foreach ($prop in $properties) {
        $current++

        $key = [string]$prop.Name
        $value = $prop.Value

        if ($useTargetKeyFilter -and -not $targetKeysByLanguage[$languageCode].Contains($key)) {
            continue
        }

        if ($null -eq $value -or [string]::IsNullOrWhiteSpace([string]$value)) {
            $script:TotalSkipped++
            $summaryByLanguage[$languageCode].skipped++
            continue
        }

        $valueString = [string]$value
        $valueLength = $valueString.Length
        if ($valueLength -gt $WarnValueLength) {
            Write-Host ("[WARN] [{0}] {1} value length ({2}) exceeds warning threshold ({3})." -f $languageCode, $key, $valueLength, $WarnValueLength) -ForegroundColor Yellow
        }

        $body = @{
            projectId = $ProjectId
            key = $key
            languageCode = $languageCode
            value = $valueString
        }

        $script:TotalRetried++
        $summaryByLanguage[$languageCode].retried++

        if (($current % 200) -eq 0) {
            Write-Host ("[INFO] Progress [{0}] {1}/{2}" -f $languageCode, $current, $totalProps)
        }

        $result = Invoke-TranslationUpsert -Endpoint $apiEndpoint -Headers $headers -Body $body -MaxRetries $RetryCount -DryRunMode:$DryRun

        switch ($result.Status) {
            "DryRun" {
                Write-Host ("SUCCESS: [{0}] {1}" -f $languageCode, $key)
                $script:TotalSuccess++
                $summaryByLanguage[$languageCode].success++
            }
            "Success" {
                Write-SuccessLine -Lang $languageCode -Key $key
                $script:TotalSuccess++
                $summaryByLanguage[$languageCode].success++
            }
            "Conflict" {
                Write-ConflictLine -Lang $languageCode -Key $key
                $script:TotalConflicts++
                $summaryByLanguage[$languageCode].conflicts++
            }
            default {
                $errorType = Get-ErrorType -StatusCode $result.StatusCode -ErrorMessage $result.Error
                if (-not $errorTypeCounts.ContainsKey($errorType)) {
                    $errorTypeCounts[$errorType] = 0
                }
                $errorTypeCounts[$errorType]++

                Write-FailureLine -Lang $languageCode -Key $key -ValueLength $valueLength -Status ([string]$result.StatusCode) -ErrorMessage $result.Error

                $script:TotalFailed++
                $summaryByLanguage[$languageCode].failed++

                $failedEntries.Add([ordered]@{
                    languageCode = $languageCode
                    key = $key
                    valueLength = $valueLength
                    status = $result.StatusCode
                    errorMessage = $result.Error
                    errorType = $errorType
                }) | Out-Null
            }
        }

        Start-Sleep -Milliseconds $DelayMs
    }
}

if ($failedEntries.Count -gt 0) {
    $failedEntries | ConvertTo-Json -Depth 6 | Set-Content -Path $resolvedFailureOutputPath -Encoding UTF8
    Write-Host ""
    Write-Host ("[INFO] Failed entries written to: {0}" -f $resolvedFailureOutputPath)
}

Write-Host ""
Write-Host "=========== RETRY SUMMARY ==========="
Write-Host ("totalRetried: {0}" -f $script:TotalRetried)
Write-Host ("totalSuccess: {0}" -f $script:TotalSuccess)
Write-Host ("totalFailed:  {0}" -f $script:TotalFailed)
Write-Host ("totalConflict:{0}" -f $script:TotalConflicts)
Write-Host ("totalSkipped: {0}" -f $script:TotalSkipped)
Write-Host ""
Write-Host "Per-language:"
foreach ($lang in ($summaryByLanguage.Keys | Sort-Object)) {
    $stats = $summaryByLanguage[$lang]
    Write-Host ("- {0}: retried={1}, success={2}, conflicts={3}, skipped={4}, failed={5}" -f $lang, $stats.retried, $stats.success, $stats.conflicts, $stats.skipped, $stats.failed)
}

if ($errorTypeCounts.Count -gt 0) {
    Write-Host ""
    Write-Host "Failures by type:"
    foreach ($k in ($errorTypeCounts.Keys | Sort-Object)) {
        Write-Host ("- {0}: {1}" -f $k, $errorTypeCounts[$k])
    }
}

if ($script:TotalFailed -gt 0) {
    exit 1
}

exit 0
