using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Tms.Api.Services;
using Tms.Domain.Entities;

namespace Tms.Api.Tests;

public sealed class GeminiRequestTests
{
    [Fact]
    public async Task SendsOnlyTheGlossaryTermsAndNotesThatTheBatchNeeds()
    {
        var hints = new TranslationHints(
            [
                new GlossaryTerm { Term = "vault" , LanguageCode = "fr", Translation = "coffre" },
                new GlossaryTerm { Term = "TMS" },
                new GlossaryTerm { Term = "unused-term" },
                new GlossaryTerm { Term = "vault", LanguageCode = "de", Translation = "Tresor" }
            ],
            new Dictionary<string, string> { ["k"] = "Button in the header", ["other"] = "unrelated-note" });
        var handler = new RecordingHandler();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new GoogleTranslateService(
            new HttpClient(handler),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Gemini:ApiKey"] = "x" }).Build(),
            cache);

        await service.TranslateBatchForLanguageWithUsageAsync(
            new Dictionary<string, string> { ["k"] = "Open the TMS vault" }, "fr", hints, CancellationToken.None);

        Assert.Contains("coffre", handler.Body);
        Assert.Contains("TMS", handler.Body);
        Assert.Contains("Button in the header", handler.Body);
        Assert.DoesNotContain("unused-term", handler.Body);
        Assert.DoesNotContain("Tresor", handler.Body);
        Assert.DoesNotContain("unrelated-note", handler.Body);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = """{"models":[]}""";
            if (request.Method == HttpMethod.Post)
            {
                Body = await request.Content!.ReadAsStringAsync(cancellationToken);
                answer = """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{\"translations\":[{\"key\":\"k\",\"value\":\"Ouvrir le coffre TMS\"}]}"}]}}]}""";
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
