using Tms.Api.Services;

namespace Tms.Api.Tests;

public sealed class GeminiFileLogTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("tms-log-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Response_IsWrittenOnlyWhenEnabled(bool enabled)
    {
        var log = Create(logResponses: enabled);

        log.Response("batch:fr", "model", 1, "the full response");

        Assert.Equal(enabled, File.Exists(log.DebugPath) && File.ReadAllText(log.DebugPath).Contains("the full response"));
    }

    [Fact]
    public void Debug_KeepsOnePreviousFileAndStaysWithinTheLimit()
    {
        var log = Create(maxDebugBytes: 1_000);

        for (var i = 0; i < 100; i++)
        {
            log.Debug($"line {i} {new string('x', 80)}");
        }

        var files = Directory.GetFiles(directory);
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.InRange(new FileInfo(file).Length, 1, 1_200));
        Assert.Contains("line 99", File.ReadAllText(log.DebugPath));
    }

    [Fact]
    public void Error_DeletesOnlyErrorLogsOlderThanAWeek()
    {
        string Name(int daysAgo) => Path.Combine(directory, $"gemini-errors-{DateTime.UtcNow.AddDays(-daysAgo):yyyy-MM-dd}.log");
        File.WriteAllText(Name(30), "old");
        File.WriteAllText(Name(3), "recent");
        File.WriteAllText(Path.Combine(directory, "gemini-errors-notes.log"), "not dated");

        Create().Error("status=400");

        Assert.False(File.Exists(Name(30)));
        Assert.True(File.Exists(Name(3)));
        Assert.True(File.Exists(Path.Combine(directory, "gemini-errors-notes.log")));
        Assert.Contains("status=400", File.ReadAllText(Name(0)));
    }

    private GeminiFileLog Create(bool logResponses = false, long maxDebugBytes = 100_000) =>
        new(directory, directory, logResponses, maxDebugBytes);
}
