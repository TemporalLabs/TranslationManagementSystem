param(
    [Parameter(Mandatory = $true)]
    [string]$ProjectId,

    [Parameter(Mandatory = $true)]
    [string]$BearerToken,

    [string]$ApiBaseUrl = "http://localhost:7055",
    [string]$InputDirectory = "../flatJson",
    [string]$InputFilePath,
    [string]$DefaultLanguage = "en",
    [int]$DelayMs = 30,
    [int]$RetryCount = 2,
    [switch]$SkipTlsValidation,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ($SkipTlsValidation) {
    [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
}

$script:TotalSent = 0
$script:TotalImported = 0
$script:TotalConflicts = 0
$script:TotalSkipped = 0
$script:TotalFailed = 0

function Write-Info {
    param([string]$Message)
    Write-Host "[INFO] $Message"
}

function Write-Warn {
    param([string]$Message)
    Write-Host "[WARN] $Message" -ForegroundColor Yellow
}

function Write-Err {
    param([string]$Message)
    Write-Host "[ERROR] $Message" -ForegroundColor Red
}

function Get-LanguageCodeFromFile {
    param([string]$FileName)

    if ($FileName -match '^([a-z]{2,3}(?:-[A-Za-z0-9]+)?)\.flat\.json$') {
        return $matches[1].ToLowerInvariant()
    }

    return $null
}

function Invoke-TranslationUpsert {
    param(
        [string]$Endpoint,
        [hashtable]$Headers,
        [string]$BodyJson,
        [int]$MaxRetries,
        [switch]$DryRunMode
    )

    if ($DryRunMode) {
        return @{ Status = "DryRun" }
    }

    $attempt = 0
    while ($true) {
        $attempt++

        try {
            Invoke-RestMethod -Method Post -Uri $Endpoint -Headers $Headers -Body $BodyJson -ContentType "application/json" | Out-Null
            return @{ Status = "Imported" }
        }
        catch {
            $statusCode = $null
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
                return @{ Status = "Conflict"; Error = $responseText }
            }

            if ($attempt -le $MaxRetries) {
                Start-Sleep -Milliseconds 200
                continue
            }

            return @{ Status = "Failed"; Error = $responseText; StatusCode = $statusCode }
        }
    }
}

function Convert-ToJsonEscapedString {
    param([string]$Value)

    if ($null -eq $Value) {
        return ""
    }

    $builder = New-Object System.Text.StringBuilder
    foreach ($ch in $Value.ToCharArray()) {
        $code = [int][char]$ch
        if ($code -eq 34) {
            [void]$builder.Append('\"')
            continue
        }

        if ($code -eq 92) {
            [void]$builder.Append('\\')
            continue
        }

        if ($code -eq 8) {
            [void]$builder.Append('\b')
            continue
        }

        if ($code -eq 12) {
            [void]$builder.Append('\f')
            continue
        }

        if ($code -eq 10) {
            [void]$builder.Append('\n')
            continue
        }

        if ($code -eq 13) {
            [void]$builder.Append('\r')
            continue
        }

        if ($code -eq 9) {
            [void]$builder.Append('\t')
            continue
        }

        if ($code -lt 32 -or $code -gt 126) {
            [void]$builder.AppendFormat('\\u{0:x4}', $code)
        }
        else {
            [void]$builder.Append($ch)
        }
    }

    return $builder.ToString()
}

function Convert-UpsertBodyToJson {
    param([hashtable]$Body)

    $projectId = Convert-ToJsonEscapedString -Value ([string]$Body.projectId)
    $key = Convert-ToJsonEscapedString -Value ([string]$Body.key)
    $languageCode = Convert-ToJsonEscapedString -Value ([string]$Body.languageCode)
    $value = Convert-ToJsonEscapedString -Value ([string]$Body.value)

    return '{' +
        '"projectId":"' + $projectId + '",' +
        '"key":"' + $key + '",' +
        '"languageCode":"' + $languageCode + '",' +
        '"value":"' + $value + '"' +
        '}'
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$apiEndpoint = "$($ApiBaseUrl.TrimEnd('/'))/api/translations"

$headers = @{
    Authorization = "Bearer $BearerToken"
    Accept = "application/json"
}

if ($InputFilePath) {
    $candidatePath = $InputFilePath
    if (-not [System.IO.Path]::IsPathRooted($candidatePath)) {
        $candidatePath = Join-Path $scriptDir $candidatePath
    }

    if (-not (Test-Path -LiteralPath $candidatePath)) {
        throw "Input file not found: '$InputFilePath'"
    }

    $resolvedFilePath = (Resolve-Path -LiteralPath $candidatePath).Path
    $orderedFiles = @(Get-Item -LiteralPath $resolvedFilePath)
    $resolvedInputDir = Split-Path -Parent $resolvedFilePath
}
else {
    $resolvedInputDir = (Resolve-Path (Join-Path $scriptDir $InputDirectory)).Path
    $allFiles = Get-ChildItem -Path $resolvedInputDir -Filter "*.flat.json" | Sort-Object Name
    if (-not $allFiles -or $allFiles.Count -eq 0) {
        throw "No *.flat.json files found in '$resolvedInputDir'."
    }

    $defaultFile = $allFiles | Where-Object { $_.Name -ieq "$DefaultLanguage.flat.json" } | Select-Object -First 1
    $otherFiles = $allFiles | Where-Object { $_.Name -ine "$DefaultLanguage.flat.json" }

    $orderedFiles = @()
    if ($defaultFile) {
        $orderedFiles += $defaultFile
    }
    $orderedFiles += $otherFiles

    if (-not $defaultFile) {
        Write-Warn "Default language file '$DefaultLanguage.flat.json' was not found. Processing available files in alphabetical order."
    }
}

Write-Info "Input directory: $resolvedInputDir"
Write-Info "API endpoint: $apiEndpoint"
Write-Info "Files to process (default first): $($orderedFiles.Name -join ', ')"

$summaryByLanguage = @{}

foreach ($file in $orderedFiles) {
    $languageCode = Get-LanguageCodeFromFile -FileName $file.Name
    if (-not $languageCode) {
        Write-Warn "Skipping file with unsupported format: $($file.Name)"
        continue
    }

    $summaryByLanguage[$languageCode] = @{
        imported = 0
        skipped = 0
        conflicts = 0
        failed = 0
    }

    Write-Info "Processing $($file.Name) as language '$languageCode'"

    $jsonRaw = Get-Content -Path $file.FullName -Raw -Encoding UTF8
    $jsonObject = $jsonRaw | ConvertFrom-Json

    foreach ($prop in $jsonObject.PSObject.Properties) {
        $key = [string]$prop.Name
        $value = $prop.Value

        if ($null -eq $value -or [string]::IsNullOrWhiteSpace([string]$value)) {
            $script:TotalSkipped++
            $summaryByLanguage[$languageCode].skipped++
            Write-Warn "[$languageCode] SKIP $key (empty/null value)"
            continue
        }

        $body = @{
            projectId = $ProjectId
            key = $key
            languageCode = $languageCode
            value = [string]$value
        }
        $bodyJson = Convert-UpsertBodyToJson -Body $body

        $script:TotalSent++

        $result = Invoke-TranslationUpsert -Endpoint $apiEndpoint -Headers $headers -BodyJson $bodyJson -MaxRetries $RetryCount -DryRunMode:$DryRun

        switch ($result.Status) {
            "DryRun" {
                Write-Info "[$languageCode] DRY-RUN $key"
            }
            "Imported" {
                $script:TotalImported++
                $summaryByLanguage[$languageCode].imported++
                Write-Info "[$languageCode] OK $key"
            }
            "Conflict" {
                $script:TotalConflicts++
                $summaryByLanguage[$languageCode].conflicts++
                Write-Warn "[$languageCode] CONFLICT $key (already exists)"
            }
            default {
                $script:TotalFailed++
                $summaryByLanguage[$languageCode].failed++
                Write-Err "[$languageCode] FAIL $key - $($result.Error)"
            }
        }

        Start-Sleep -Milliseconds $DelayMs
    }
}

Write-Host ""
Write-Host "=========== IMPORT SUMMARY ==========="
Write-Host "Total Sent:      $script:TotalSent"
Write-Host "Total Imported:  $script:TotalImported"
Write-Host "Total Conflicts: $script:TotalConflicts"
Write-Host "Total Skipped:   $script:TotalSkipped"
Write-Host "Total Failed:    $script:TotalFailed"
Write-Host ""
Write-Host "Per-language:"

foreach ($lang in ($summaryByLanguage.Keys | Sort-Object)) {
    $stats = $summaryByLanguage[$lang]
    Write-Host ("- {0}: imported={1}, conflicts={2}, skipped={3}, failed={4}" -f $lang, $stats.imported, $stats.conflicts, $stats.skipped, $stats.failed)
}

if ($script:TotalFailed -gt 0) {
    exit 1
}

exit 0
