namespace Tms.Api.Services;

/// <summary>
/// The model stopped at its output-token ceiling, so the returned JSON is incomplete.
/// Callers should split the payload and retry the halves rather than re-sending the same chunk.
/// </summary>
/// <remarks>
/// Deliberately not derived from <see cref="JsonException"/>: the parse-retry loops catch
/// JsonException and re-send the identical payload to the identical model, which would truncate again.
/// </remarks>
public sealed class GeminiTruncatedResponseException : Exception
{
    public GeminiTruncatedResponseException(string message)
        : base(message)
    {
    }

    public GeminiTruncatedResponseException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The model refused the request (safety, recitation, blocklist) or the prompt itself was blocked.
/// Retrying the same content is pointless; splitting only helps to isolate the offending key.
/// </summary>
public sealed class GeminiContentBlockedException : Exception
{
    public GeminiContentBlockedException(string message)
        : base(message)
    {
    }

    public GeminiContentBlockedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
