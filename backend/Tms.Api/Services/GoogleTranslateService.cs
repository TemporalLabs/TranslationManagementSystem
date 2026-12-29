using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Tms.Api.Services;

public interface IGoogleTranslateService
{
    Task<string> TranslateAsync(string sourceText, string sourceLanguage, string targetLanguage, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, string>> TranslateManyAsync(string sourceText, IReadOnlyCollection<string> targetLanguages, CancellationToken cancellationToken);
    Task<TranslateManyResult> TranslateManyWithUsageAsync(string sourceText, IReadOnlyCollection<string> targetLanguages, CancellationToken cancellationToken);
    Task<TranslateLanguageBatchResult> TranslateBatchForLanguageWithUsageAsync(IReadOnlyDictionary<string, string> textsByKey, string targetLanguage, CancellationToken cancellationToken);
}

public sealed record TranslateManyResult(IReadOnlyDictionary<string, string> Translations, int TotalTokensUsed);

public sealed record TranslateLanguageBatchResult(IReadOnlyDictionary<string, string> TranslationsByKey, int TotalTokensUsed);

public sealed class GoogleTranslateService : IGoogleTranslateService
{
    private const string DefaultModel = "gemini-2.5-flash";
    private static readonly object LogSync = new();
    private const int ErrorLogRetentionDays = 7;
    private static readonly JsonSerializerOptions GeminiJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,

        // The request records carry optional fields (systemInstruction, thinkingConfig, ...).
        // Serializing them as explicit nulls makes the Gemini API reject the request with a 400.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Response schema forcing a closed, complete JSON shape. Translation keys are dynamic, and a
    /// responseSchema can only declare static property names, so results come back as an array of
    /// {key, value} pairs rather than a {key: value} object.
    /// </summary>
    private static readonly object TranslationResponseSchema = new Dictionary<string, object>
    {
        ["type"] = "OBJECT",
        ["properties"] = new Dictionary<string, object>
        {
            ["translations"] = new Dictionary<string, object>
            {
                ["type"] = "ARRAY",
                ["items"] = new Dictionary<string, object>
                {
                    ["type"] = "OBJECT",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["key"] = new Dictionary<string, object> { ["type"] = "STRING" },
                        ["value"] = new Dictionary<string, object> { ["type"] = "STRING" }
                    },
                    ["required"] = new[] { "key", "value" },
                    ["propertyOrdering"] = new[] { "key", "value" }
                }
            }
        },
        ["required"] = new[] { "translations" }
    };

    private const string LocalizationSystemInstruction =
        "You are a professional software-localization engine. You translate UI strings. " +
        "You never return the source text unchanged unless the string is a proper noun. " +
        "You preserve placeholders such as {count}, {{name}}, %s, :name and <b>...</b> exactly as they appear. " +
        "You never add commentary.";

    private readonly HttpClient httpClient;
    private readonly IConfiguration configuration;
    private readonly IMemoryCache cache;

    public GoogleTranslateService(HttpClient httpClient, IConfiguration configuration, IMemoryCache cache)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        this.cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    public async Task<string> TranslateAsync(string sourceText, string sourceLanguage, string targetLanguage, CancellationToken cancellationToken)
    {
        var result = await TranslateManyAsync(sourceText, new[] { targetLanguage }, cancellationToken);
        return result.TryGetValue(targetLanguage, out var translated) ? translated : string.Empty;
    }

    public async Task<IReadOnlyDictionary<string, string>> TranslateManyAsync(
        string sourceText,
        IReadOnlyCollection<string> targetLanguages,
        CancellationToken cancellationToken)
    {
        var result = await TranslateManyWithUsageAsync(sourceText, targetLanguages, cancellationToken);
        return result.Translations;
    }

    public async Task<TranslateManyResult> TranslateManyWithUsageAsync(
        string sourceText,
        IReadOnlyCollection<string> targetLanguages,
        CancellationToken cancellationToken)
    {
        var normalizedText = sourceText?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedText))
        {
            throw new ArgumentException("Source text is required.", nameof(sourceText));
        }

        var normalizedLanguages = NormalizeLanguages(targetLanguages);
        if (normalizedLanguages.Length == 0)
        {
            throw new ArgumentException("At least one target language is required.", nameof(targetLanguages));
        }

        var prompt = BuildMultiLanguagePrompt(normalizedText, normalizedLanguages);
        var (values, tokensUsed) = await ExecuteStructuredTranslationAsync(
            prompt,
            normalizedLanguages,
            stage: "bulk",
            cancellationToken);

        var result = new Dictionary<string, string>(values, StringComparer.Ordinal);
        var totalTokensUsed = tokensUsed;

        // Short strings are sometimes echoed back untranslated; re-ask per language with a stricter prompt.
        var languagesNeedingRetry = result
            .Where(x => NeedsStrictRetry(normalizedText, x.Value, x.Key))
            .Select(x => x.Key)
            .ToArray();

        if (languagesNeedingRetry.Length > 0)
        {
            var retryResult = await RetryLikelyUntranslatedAsync(normalizedText, languagesNeedingRetry, cancellationToken);
            totalTokensUsed += retryResult.TotalTokensUsed;

            foreach (var pair in retryResult.Translations)
            {
                if (!string.IsNullOrWhiteSpace(pair.Value))
                {
                    result[pair.Key] = pair.Value;
                }
            }
        }

        return new TranslateManyResult(result, totalTokensUsed);
    }

    public async Task<TranslateLanguageBatchResult> TranslateBatchForLanguageWithUsageAsync(
        IReadOnlyDictionary<string, string> textsByKey,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        if (textsByKey is null || textsByKey.Count == 0)
        {
            throw new ArgumentException("At least one text is required.", nameof(textsByKey));
        }

        if (string.IsNullOrWhiteSpace(targetLanguage))
        {
            throw new ArgumentException("Target language is required.", nameof(targetLanguage));
        }

        var normalizedLanguage = targetLanguage.Trim().ToLowerInvariant();
        var normalizedTexts = textsByKey
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key.Trim(), x => x.Value.Trim(), StringComparer.Ordinal);

        if (normalizedTexts.Count == 0)
        {
            throw new ArgumentException("At least one non-empty text is required.", nameof(textsByKey));
        }

        var prompt = BuildSingleLanguageBatchPrompt(normalizedTexts, normalizedLanguage);
        var (values, tokensUsed) = await ExecuteStructuredTranslationAsync(
            prompt,
            normalizedTexts.Keys.ToArray(),
            stage: $"batch:{normalizedLanguage}",
            cancellationToken);

        return new TranslateLanguageBatchResult(values, tokensUsed);
    }

    /// <summary>
    /// Runs one structured-output translation request and returns the key -> value map.
    /// </summary>
    /// <remarks>
    /// This method never returns source text. An earlier version fell back to echoing the input
    /// whenever the provider had returned any HTTP 200, which silently wrote English into
    /// target-language columns and marked the job successful; because the cell was then non-empty,
    /// the "missing translation" checks never revisited it. Failures must be loud.
    /// </remarks>
    private async Task<(IReadOnlyDictionary<string, string> Values, int TokensUsed)> ExecuteStructuredTranslationAsync(
        string prompt,
        IReadOnlyCollection<string> expectedKeys,
        string stage,
        CancellationToken cancellationToken)
    {
        var apiKey = GetConfiguredApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Gemini API key is not configured. Set Gemini:ApiKey in appsettings or environment variables.");
        }

        var emptyResponseRetries = GetInt("Gemini:EmptyResponseRetries", 2, 0, 3);
        var transientRetries = GetInt("Gemini:TransientRetries", 3, 0, 5);
        var chunkBudgetSeconds = GetInt("Gemini:ChunkBudgetSeconds", 180, 10, 900);
        var apiVersion = GetApiVersion();

        var requestBody = new GeminiGenerateRequest(
            [new GeminiContent([new GeminiPart(prompt)])],
            BuildGenerationConfig(),
            new GeminiContent([new GeminiPart(LocalizationSystemInstruction)]));

        // Outer budget covering every model, attempt and backoff sleep for this chunk.
        // Individual HTTP attempts get their own, shorter timeout inside PostGenerateContentWithRetryAsync.
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetCts.CancelAfter(TimeSpan.FromSeconds(chunkBudgetSeconds));

        Exception? lastProviderError = null;
        var totalTokensUsed = 0;

        try
        {
            var generateCapableModels = await GetGenerateCapableModelsAsync(apiKey, apiVersion, budgetCts.Token);

            foreach (var model in GetModelCandidates(generateCapableModels))
            {
                for (var attempt = 0; attempt <= emptyResponseRetries; attempt++)
                {
                    var endpoint = $"https://generativelanguage.googleapis.com/{apiVersion}/models/{model}:generateContent?key={Uri.EscapeDataString(apiKey)}";

                    var (statusCode, responseText, isSuccessStatusCode) = await PostGenerateContentWithRetryAsync(
                        endpoint,
                        requestBody,
                        budgetCts.Token,
                        transientRetries);

                    LogGeminiResponse(stage, model, attempt + 1, responseText);
                    totalTokensUsed += ExtractTokenUsage(responseText);

                    if (!isSuccessStatusCode)
                    {
                        var providerError = new HttpRequestException(
                            $"Gemini API request failed ({(int)statusCode}) using model '{model}': {Truncate(responseText, 500)}",
                            null,
                            statusCode);

                        LogGeminiError(stage, model, attempt + 1, statusCode, null, null, Truncate(responseText, 800));

                        if (statusCode == HttpStatusCode.NotFound)
                        {
                            // Only a missing model is worth trying the next candidate for.
                            lastProviderError = providerError;
                            break;
                        }

                        throw providerError;
                    }

                    var geminiResponse = JsonSerializer.Deserialize<GeminiGenerateResponse>(responseText, GeminiJsonOptions);

                    // Truncation and refusals get their own exception types: re-sending the identical
                    // payload to the identical model would fail in exactly the same way.
                    ThrowOnBadFinishReason(geminiResponse, model, expectedKeys.Count, stage);

                    var rawJson = ExtractResponseText(geminiResponse);
                    if (string.IsNullOrWhiteSpace(rawJson))
                    {
                        lastProviderError = new JsonException(
                            $"Gemini returned an empty response for stage '{stage}' using model '{model}' (attempt {attempt + 1}/{emptyResponseRetries + 1}).");

                        LogGeminiError(stage, model, attempt + 1, statusCode, null, null, "Empty response body.");
                        continue;
                    }

                    try
                    {
                        var parsed = ParseStructuredTranslations(rawJson);
                        var normalized = NormalizeStructuredResult(expectedKeys, parsed, stage, model);
                        return (normalized, totalTokensUsed);
                    }
                    catch (JsonException ex)
                    {
                        lastProviderError = new JsonException(
                            $"Gemini returned unparseable JSON for stage '{stage}' using model '{model}' (attempt {attempt + 1}/{emptyResponseRetries + 1}).",
                            ex);

                        LogGeminiError(stage, model, attempt + 1, statusCode, null, null, Truncate(ex.Message, 800));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The chunk budget expired. Surface it as TimeoutException: a raw TaskCanceledException
            // escapes the job worker's catch filter and takes down the entire job.
            throw new TimeoutException($"Gemini exceeded the {chunkBudgetSeconds}s budget for stage '{stage}'.");
        }

        throw lastProviderError
            ?? new JsonException($"Gemini returned no usable response for stage '{stage}' across all configured models.");
    }

    private GeminiGenerationConfig BuildGenerationConfig()
    {
        var maxOutputTokens = GetInt("Gemini:MaxOutputTokens", 8192, 256, 65536);
        var thinkingBudget = GetInt("Gemini:ThinkingBudget", 0, 0, 24576);

        return new GeminiGenerationConfig(
            Temperature: 0.2,
            MaxOutputTokens: maxOutputTokens,
            ResponseMimeType: "application/json",
            ResponseSchema: TranslationResponseSchema,

            // gemini-2.5-flash turns dynamic thinking on by default. Thinking tokens are billed as
            // output and consume the maxOutputTokens allowance, starving the translation itself and
            // truncating the JSON. Translation needs no reasoning.
            ThinkingConfig: new GeminiThinkingConfig(thinkingBudget));
    }

    private static void ThrowOnBadFinishReason(GeminiGenerateResponse? response, string model, int keyCount, string stage)
    {
        var blockReason = response?.PromptFeedback?.BlockReason;
        if (!string.IsNullOrWhiteSpace(blockReason))
        {
            throw new GeminiContentBlockedException($"Gemini blocked the prompt for stage '{stage}': {blockReason}.");
        }

        var finishReason = response?.Candidates?.FirstOrDefault()?.FinishReason;
        if (string.IsNullOrWhiteSpace(finishReason))
        {
            return;
        }

        if (string.Equals(finishReason, "MAX_TOKENS", StringComparison.OrdinalIgnoreCase))
        {
            throw new GeminiTruncatedResponseException(
                $"Model '{model}' hit MAX_TOKENS for {keyCount} item(s) in stage '{stage}'; the response is truncated.");
        }

        var blockedReasons = new[] { "SAFETY", "RECITATION", "PROHIBITED_CONTENT", "BLOCKLIST", "SPII" };
        if (blockedReasons.Contains(finishReason, StringComparer.OrdinalIgnoreCase))
        {
            throw new GeminiContentBlockedException($"Model '{model}' refused stage '{stage}': finishReason={finishReason}.");
        }
    }

    private static IReadOnlyDictionary<string, string> NormalizeStructuredResult(
        IReadOnlyCollection<string> expectedKeys,
        IReadOnlyDictionary<string, string> parsed,
        string stage,
        string model)
    {
        var missing = expectedKeys.Count(key => !parsed.ContainsKey(key));

        // A materially short array means the model stopped early. Treat it as truncation so the caller
        // splits and retries, instead of silently persisting blanks for the absent keys.
        if (missing > 0 && missing * 5 > expectedKeys.Count)
        {
            throw new GeminiTruncatedResponseException(
                $"Model '{model}' returned {expectedKeys.Count - missing}/{expectedKeys.Count} item(s) for stage '{stage}'.");
        }

        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in expectedKeys)
        {
            normalized[key] = parsed.TryGetValue(key, out var value) ? value : string.Empty;
        }

        return normalized;
    }

    private static Dictionary<string, string> ParseStructuredTranslations(string rawText)
    {
        var trimmed = CleanResponseText(rawText);
        var payload = JsonSerializer.Deserialize<StructuredTranslationPayload>(trimmed, GeminiJsonOptions);

        if (payload?.Translations is null)
        {
            throw new JsonException("Gemini response did not contain a 'translations' array.");
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in payload.Translations)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Key))
            {
                continue;
            }

            result[item.Key.Trim()] = (item.Value ?? string.Empty).Trim();
        }

        return result;
    }

    private static string[] NormalizeLanguages(IReadOnlyCollection<string> targetLanguages)
    {
        return targetLanguages
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private int GetInt(string key, int defaultValue, int min, int max)
    {
        return int.TryParse(configuration[key], out var parsed) ? Math.Clamp(parsed, min, max) : defaultValue;
    }

    private static string CleanResponseText(string rawText)
    {
        var trimmed = rawText.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            trimmed = Regex.Replace(trimmed, "^```(?:json)?\\s*|\\s*```$", string.Empty, RegexOptions.IgnoreCase);
        }

        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed[start..(end + 1)];
        }

        return trimmed;
    }

    private static string? ExtractResponseText(GeminiGenerateResponse? response)
    {
        if (response?.Candidates is null)
        {
            return null;
        }

        var parts = new List<string>();

        foreach (var candidate in response.Candidates)
        {
            if (candidate?.Content?.Parts is null)
            {
                continue;
            }

            foreach (var part in candidate.Content.Parts)
            {
                if (!string.IsNullOrWhiteSpace(part?.Text))
                {
                    parts.Add(part.Text.Trim());
                }
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        return string.Join("\n", parts);
    }

    private static string BuildSingleLanguageBatchPrompt(IReadOnlyDictionary<string, string> textsByKey, string targetLanguage)
    {
        var items = JsonSerializer.Serialize(textsByKey.Select(x => new { key = x.Key, value = x.Value }));

        return
            $"Translate each item's \"value\" from the source language into {targetLanguage}.\n" +
            "Return exactly one output item per input item, preserving the same \"key\".\n" +
            "Translate every item. Do not omit, merge or reorder items.\n" +
            $"Items:\n{items}";
    }

    private static string BuildMultiLanguagePrompt(string text, IReadOnlyCollection<string> targetLanguages)
    {
        var items = JsonSerializer.Serialize(targetLanguages.Select(language => new { key = language, value = text }));

        return
            "Translate each item's \"value\" into the language named by its \"key\" (an ISO language code).\n" +
            "Return exactly one output item per input item, preserving the same \"key\".\n" +
            "Use the native script of each target language. Never return the source text unchanged.\n" +
            $"Items:\n{items}";
    }

    private async Task<(HttpStatusCode StatusCode, string ResponseText, bool IsSuccessStatusCode)> PostGenerateContentWithRetryAsync(
        string endpoint,
        GeminiGenerateRequest requestBody,
        CancellationToken cancellationToken,
        int transientRetries)
    {
        var baseDelayMs = GetInt("Gemini:TransientRetryBaseDelayMs", 1000, 100, 5000);
        var maxRetryDelayMs = GetInt("Gemini:MaxRetryDelayMs", 60_000, 1000, 120_000);
        var attemptTimeoutSeconds = GetInt("Gemini:TimeoutSeconds", 60, 5, 120);

        for (var attempt = 0; ; attempt++)
        {
            var start = DateTime.UtcNow;

            // Per-attempt timeout. The caller's token additionally carries the whole-chunk budget,
            // so a single stalled request can no longer consume the entire allowance.
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(TimeSpan.FromSeconds(attemptTimeoutSeconds));

            using var response = await httpClient.PostAsJsonAsync(endpoint, requestBody, GeminiJsonOptions, attemptCts.Token);
            var responseText = await response.Content.ReadAsStringAsync(attemptCts.Token);
            var durationMs = (int)Math.Max(0, (DateTime.UtcNow - start).TotalMilliseconds);
            var requestId = GetRequestId(response);

            if (response.IsSuccessStatusCode)
            {
                return (response.StatusCode, responseText, true);
            }

            if (!IsTransientProviderStatus(response.StatusCode) || attempt >= transientRetries)
            {
                LogGeminiError(
                    stage: "request",
                    model: null,
                    attempt: attempt + 1,
                    statusCode: response.StatusCode,
                    durationMs: durationMs,
                    requestId: requestId,
                    message: Truncate(responseText, 800));
                return (response.StatusCode, responseText, false);
            }

            // Prefer the delay the server asked for. Exponential backoff alone retries inside the same
            // exhausted quota window on a 429 and is guaranteed to fail again.
            var serverDelayMs = GetServerRequestedRetryDelayMs(response, responseText);
            var backoffMs = (int)Math.Min(8000, baseDelayMs * Math.Pow(2, attempt)) + Random.Shared.Next(0, 250);
            var delayMs = Math.Min(Math.Max(serverDelayMs ?? backoffMs, backoffMs), maxRetryDelayMs);

            LogDebug($"[Gemini] Transient status {(int)response.StatusCode}; retrying in {delayMs}ms " +
                     $"(attempt {attempt + 1}/{transientRetries + 1}, serverRequested={serverDelayMs?.ToString() ?? "n/a"}ms).");
            await Task.Delay(delayMs, cancellationToken);
        }
    }

    /// <summary>
    /// Reads the retry delay the server asked for, from either the Retry-After header or the
    /// RetryInfo entry in a Gemini error payload. Returns null when neither is present.
    /// </summary>
    private static int? GetServerRequestedRetryDelayMs(HttpResponseMessage response, string responseText)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is not null)
        {
            if (retryAfter.Delta is { } delta)
            {
                return (int)Math.Max(0, delta.TotalMilliseconds);
            }

            if (retryAfter.Date is { } date)
            {
                return (int)Math.Max(0, (date - DateTimeOffset.UtcNow).TotalMilliseconds);
            }
        }

        // google.rpc.RetryInfo, e.g. { "error": { "details": [ { "@type": "...RetryInfo", "retryDelay": "37s" } ] } }
        try
        {
            using var document = JsonDocument.Parse(responseText);
            if (!document.RootElement.TryGetProperty("error", out var error)
                || !error.TryGetProperty("details", out var details)
                || details.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var detail in details.EnumerateArray())
            {
                if (!detail.TryGetProperty("retryDelay", out var retryDelay)
                    || retryDelay.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var raw = retryDelay.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                // Protobuf Duration is rendered as seconds with an "s" suffix, e.g. "37s" or "1.5s".
                var trimmed = raw.Trim().TrimEnd('s', 'S');
                if (double.TryParse(trimmed, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                {
                    return (int)Math.Max(0, seconds * 1000);
                }
            }
        }
        catch (JsonException)
        {
            // Error body was not JSON; fall through to plain backoff.
        }

        return null;
    }

    private static bool IsTransientProviderStatus(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout
            or HttpStatusCode.InternalServerError;
    }

    private static int ExtractTokenUsage(string responseText)
    {
        try
        {
            using var document = JsonDocument.Parse(responseText);
            if (!document.RootElement.TryGetProperty("usageMetadata", out var usageMetadata))
            {
                return 0;
            }

            if (!usageMetadata.TryGetProperty("totalTokenCount", out var totalTokenCount))
            {
                return 0;
            }

            return totalTokenCount.ValueKind switch
            {
                JsonValueKind.Number when totalTokenCount.TryGetInt32(out var parsed) => Math.Max(0, parsed),
                JsonValueKind.String when int.TryParse(totalTokenCount.GetString(), out var parsedFromString) => Math.Max(0, parsedFromString),
                _ => 0
            };
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Best-effort second pass for languages whose value came back identical to the source.
    /// </summary>
    /// <remarks>
    /// Routed through <see cref="ExecuteStructuredTranslationAsync"/> so it inherits transient retry,
    /// structured output and the timeout budget. The previous implementation called the endpoint
    /// directly and therefore had no retry at all.
    /// </remarks>
    private async Task<TranslateManyResult> RetryLikelyUntranslatedAsync(
        string sourceText,
        IReadOnlyCollection<string> languages,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var totalTokensUsed = 0;

        foreach (var language in languages)
        {
            try
            {
                var prompt = BuildStrictSingleLanguagePrompt(sourceText, language);
                var (values, tokens) = await ExecuteStructuredTranslationAsync(
                    prompt,
                    new[] { language },
                    stage: $"strict-retry:{language}",
                    cancellationToken);

                totalTokensUsed += tokens;

                if (values.TryGetValue(language, out var translated)
                    && !NeedsStrictRetry(sourceText, translated, language))
                {
                    result[language] = translated;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException
                or GeminiTruncatedResponseException or GeminiContentBlockedException)
            {
                // The caller keeps whatever the first pass produced; this pass is an improvement, not a gate.
                LogDebug($"[Gemini] Strict retry failed for '{language}': {ex.Message}");
            }
        }

        return new TranslateManyResult(result, totalTokensUsed);
    }

    private static bool NeedsStrictRetry(string sourceText, string translatedText, string targetLanguage)
    {
        if (string.Equals(targetLanguage, "en", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var source = sourceText.Trim();
        var translated = (translatedText ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(translated))
        {
            return true;
        }

        return string.Equals(source, translated, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildStrictSingleLanguagePrompt(string text, string language)
    {
        var items = JsonSerializer.Serialize(new[] { new { key = language, value = text } });

        return
            $"Translate the item's \"value\" into {language}.\n" +
            "This is a retry: an earlier attempt returned the source text unchanged, which is wrong.\n" +
            "Return a genuine translation in the native script of the target language.\n" +
            "Return exactly one output item, preserving the same \"key\".\n" +
            $"Items:\n{items}";
    }

    private static void LogGeminiResponse(string stage, string model, int attempt, string responseText)
    {
        LogDebug($"[Gemini][{stage}][model={model}][attempt={attempt}] full response START");
        LogDebug(responseText);
        LogDebug($"[Gemini][{stage}][model={model}][attempt={attempt}] full response END");
    }

    private static void LogGeminiError(
        string stage,
        string? model,
        int attempt,
        HttpStatusCode? statusCode,
        int? durationMs,
        string? requestId,
        string message)
    {
        try
        {
            var logPath = GetErrorLogPath();
            var statusText = statusCode.HasValue ? ((int)statusCode.Value).ToString() : "n/a";
            var durationText = durationMs.HasValue ? durationMs.Value.ToString() : "n/a";
            var modelText = string.IsNullOrWhiteSpace(model) ? "n/a" : model;
            var requestText = string.IsNullOrWhiteSpace(requestId) ? "n/a" : requestId;
            var safeMessage = message?.Replace(Environment.NewLine, " ", StringComparison.Ordinal) ?? string.Empty;

            var line = string.Join(
                " | ",
                $"utc={DateTime.UtcNow:O}",
                $"stage={stage}",
                $"model={modelText}",
                $"attempt={attempt}",
                $"status={statusText}",
                $"durationMs={durationText}",
                $"requestId={requestText}",
                $"message={Truncate(safeMessage, 800)}");

            lock (LogSync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath) ?? Directory.GetCurrentDirectory());
                File.AppendAllText(logPath, line + Environment.NewLine);
                CleanupOldErrorLogs();
            }
        }
        catch
        {
            // Ignore logging IO failures.
        }
    }

    private static void LogDebug(string message)
    {
        Console.WriteLine(message);

        try
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "gemini-debug.log");
            lock (LogSync)
            {
                File.AppendAllText(logPath, $"{DateTime.UtcNow:O} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Ignore logging IO failures.
        }
    }

    private static string GetErrorLogPath()
    {
        var baseDir = Directory.GetCurrentDirectory();
        var fileName = $"gemini-errors-{DateTime.UtcNow:yyyy-MM-dd}.log";
        return Path.Combine(baseDir, fileName);
    }

    private static void CleanupOldErrorLogs()
    {
        var baseDir = Directory.GetCurrentDirectory();
        if (!Directory.Exists(baseDir))
        {
            return;
        }

        var cutoff = DateTime.UtcNow.Date.AddDays(-ErrorLogRetentionDays);
        foreach (var file in Directory.EnumerateFiles(baseDir, "gemini-errors-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var parts = name.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 3)
            {
                continue;
            }

            var datePart = parts[^1];
            if (!DateTime.TryParse(datePart, out var parsedDate))
            {
                continue;
            }

            if (parsedDate < cutoff)
            {
                File.Delete(file);
            }
        }
    }

    private static string? GetRequestId(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("x-request-id", out var requestIds))
        {
            return requestIds.FirstOrDefault();
        }

        if (response.Headers.TryGetValues("x-goog-request-id", out var googRequestIds))
        {
            return googRequestIds.FirstOrDefault();
        }

        return null;
    }


    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private string? GetConfiguredApiKey()
    {
        var candidates = new[]
        {
            configuration["Gemini:ApiKey"],
            configuration["GoogleTranslate:ApiKey"]
        };

        foreach (var candidate in candidates)
        {
            if (!IsPlaceholder(candidate))
            {
                return candidate!.Trim();
            }
        }

        return null;
    }

    private static bool IsPlaceholder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        return trimmed.StartsWith("replace-with", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("your-", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "changeme", StringComparison.OrdinalIgnoreCase);
    }

    private string GetApiVersion()
    {
        var configured = configuration["Gemini:ApiVersion"]?.Trim();

        // v1beta, not v1: responseSchema and thinkingConfig are not available on v1.
        return string.IsNullOrWhiteSpace(configured) ? "v1beta" : configured;
    }

    private IEnumerable<string> GetModelCandidates(HashSet<string> generateCapableModels)
    {
        var configured = NormalizeModelName(configuration["Gemini:Model"]);
        var candidates = new[]
        {
            configured,
            "gemini-2.5-flash",
            "gemini-2.5-flash-lite"
        };

        var normalized = candidates
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => NormalizeModelName(x)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (generateCapableModels.Count == 0)
        {
            return normalized;
        }

        var filtered = normalized
            .Where(x => generateCapableModels.Contains(x))
            .ToList();

        if (filtered.Count > 0)
        {
            return filtered;
        }

        // Fall back to discovered supported models if configured/preferred models are unavailable.
        return generateCapableModels;
    }

    /// <summary>
    /// Model discovery, cached for an hour.
    /// </summary>
    /// <remarks>
    /// This used to issue an uncached HTTPS GET on every single translate call, inside the same
    /// timeout budget as the translation itself — pure overhead on the hot path.
    /// An empty result is never cached, so one transient outage cannot pin "no models" for an hour.
    /// </remarks>
    private async Task<HashSet<string>> GetGenerateCapableModelsAsync(string apiKey, string apiVersion, CancellationToken cancellationToken)
    {
        var cacheKey = $"gemini:models:{apiVersion}";
        if (cache.TryGetValue(cacheKey, out HashSet<string>? cached) && cached is { Count: > 0 })
        {
            return cached;
        }

        var discovered = await FetchGenerateCapableModelsAsync(apiKey, apiVersion, cancellationToken);
        if (discovered.Count > 0)
        {
            cache.Set(cacheKey, discovered, TimeSpan.FromHours(1));
        }

        return discovered;
    }

    private async Task<HashSet<string>> FetchGenerateCapableModelsAsync(string apiKey, string apiVersion, CancellationToken cancellationToken)
    {
        var endpoint = $"https://generativelanguage.googleapis.com/{apiVersion}/models?key={Uri.EscapeDataString(apiKey)}";

        try
        {
            using var response = await httpClient.GetAsync(endpoint, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var payload = await JsonSerializer.DeserializeAsync<GeminiListModelsResponse>(stream, GeminiJsonOptions, cancellationToken);

            if (payload?.Models is null)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            return payload.Models
                .Where(model => model.SupportedGenerationMethods is not null
                    && model.SupportedGenerationMethods.Any(method => string.Equals(method, "generateContent", StringComparison.OrdinalIgnoreCase)))
                .Select(model => NormalizeModelName(model.Name))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string? NormalizeModelName(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return null;
        }

        var trimmed = modelName.Trim();
        return trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? trimmed["models/".Length..]
            : trimmed;
    }

    private sealed record GeminiGenerateRequest(
        List<GeminiContent> Contents,
        GeminiGenerationConfig GenerationConfig,
        GeminiContent? SystemInstruction = null);

    private sealed record GeminiContent(List<GeminiPart> Parts);

    private sealed record GeminiPart(string Text);

    private sealed record GeminiGenerationConfig(
        double Temperature,
        int? MaxOutputTokens = null,
        string? ResponseMimeType = null,
        object? ResponseSchema = null,
        GeminiThinkingConfig? ThinkingConfig = null);

    private sealed record GeminiThinkingConfig(int ThinkingBudget);

    private sealed record GeminiGenerateResponse(
        List<GeminiCandidate>? Candidates,
        GeminiPromptFeedback? PromptFeedback = null);

    private sealed record GeminiCandidate(GeminiContentResponse? Content, string? FinishReason = null);

    private sealed record GeminiPromptFeedback(string? BlockReason);

    private sealed record GeminiContentResponse(List<GeminiPartResponse>? Parts);

    private sealed record GeminiPartResponse(string? Text);

    private sealed record StructuredTranslationPayload(List<StructuredTranslationItem>? Translations);

    private sealed record StructuredTranslationItem(string? Key, string? Value);

    private sealed record GeminiListModelsResponse(List<GeminiModel>? Models);

    private sealed record GeminiModel(string Name, List<string>? SupportedGenerationMethods);
}
