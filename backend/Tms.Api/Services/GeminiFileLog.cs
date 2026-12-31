using System.Globalization;

namespace Tms.Api.Services;

/// <summary>File logging for the Gemini client. Never throws: logging must not break a translation.</summary>
public sealed class GeminiFileLog(string debugDirectory, string errorDirectory, bool logResponses, long maxDebugBytes)
{
    private const int ErrorLogRetentionDays = 7;
    private const string ErrorLogPrefix = "gemini-errors-";

    private static readonly object Sync = new();

    public string DebugPath { get; } = Path.Combine(debugDirectory, "gemini-debug.log");

    public void Response(string stage, string model, int attempt, string responseText)
    {
        if (!logResponses)
        {
            return;
        }

        Debug($"[Gemini][{stage}][model={model}][attempt={attempt}] full response START");
        Debug(responseText);
        Debug($"[Gemini][{stage}][model={model}][attempt={attempt}] full response END");
    }

    public void Debug(string message)
    {
        Console.WriteLine(message);

        try
        {
            lock (Sync)
            {
                var file = new FileInfo(DebugPath);
                if (file.Exists && file.Length >= maxDebugBytes)
                {
                    file.MoveTo(DebugPath + ".old", overwrite: true);
                }

                File.AppendAllText(DebugPath, $"{DateTime.UtcNow:O} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Ignore logging IO failures.
        }
    }

    public void Error(string line)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(errorDirectory);
                File.AppendAllText(
                    Path.Combine(errorDirectory, $"{ErrorLogPrefix}{DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log"),
                    line + Environment.NewLine);
                CleanupOldErrorLogs();
            }
        }
        catch
        {
            // Ignore logging IO failures.
        }
    }

    private void CleanupOldErrorLogs()
    {
        var cutoff = DateTime.UtcNow.Date.AddDays(-ErrorLogRetentionDays);
        foreach (var file in Directory.EnumerateFiles(errorDirectory, $"{ErrorLogPrefix}*.log"))
        {
            var datePart = Path.GetFileNameWithoutExtension(file)[ErrorLogPrefix.Length..];
            if (DateTime.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date < cutoff)
            {
                File.Delete(file);
            }
        }
    }
}
