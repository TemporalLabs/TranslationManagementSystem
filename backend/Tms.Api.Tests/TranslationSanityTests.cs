using Tms.Api.Services;

namespace Tms.Api.Tests;

public sealed class TranslationSanityTests
{
    [Theory]
    [InlineData("Hello {{user}}", "Bonjour")]
    [InlineData("Hello {{user}}", "Bonjour {{utilisateur}}")]
    [InlineData("Hello {{user}}", "Bonjour {user}")]
    [InlineData("Hello {user}", "Bonjour {User}")]
    [InlineData("{{a}} of {{b}}", "{{a}} sur {{a}}")]
    [InlineData("Deleted %s", "Supprimé")]
    [InlineData("%1$s of %2$s", "%1$s sur %1$s")]
    [InlineData("Read <strong>this</strong>", "Lisez <strong>ceci")]
    [InlineData("Hello", "Bonjour {{user}}")]
    public void ChangedPlaceholdersAreRejected(string source, string translated)
    {
        Assert.Contains("placeholder", TranslationSanity.RejectionReason(source, translated, "fr"));
    }

    [Theory]
    [InlineData("{{count}} of {{total}} users", "{{total}} utilisateurs, dont {{count}}")]
    [InlineData("Hello {{user}}", "Bonjour {{ user }}")]
    [InlineData("Read <strong>this</strong><br>", "Lisez <strong>ceci</strong><br/>")]
    [InlineData("Saved 100% safely", "Enregistré à 100 % en sécurité")]
    [InlineData("if a < b", "si a < b alors")]
    [InlineData("{count, plural, one {# item} other {# items}}", "{count, plural, one {# élément} other {# éléments}}")]
    public void EquivalentPlaceholdersAreAccepted(string source, string translated)
    {
        Assert.Null(TranslationSanity.RejectionReason(source, translated, "fr"));
    }

    [Fact]
    public void IcuMessageMustKeepItsArgument()
    {
        Assert.Contains(
            "placeholder",
            TranslationSanity.RejectionReason("{count, plural, other {# items}}", "{nombre, plural, other {# éléments}}", "fr"));
    }

    [Theory]
    [InlineData("Iraje Privileged Access", "ja", "Iraje Privileged Access", true)]
    [InlineData("Open Iraje Privileged Access", "ja", "Open Iraje Privileged Access", false)]
    public void TextMadeOnlyOfKeptTermsMayStayAsItIs(string source, string language, string translated, bool accepted)
    {
        Assert.Equal(accepted, TranslationSanity.RejectionReason(source, translated, language, ["Iraje Privileged Access"]) is null);
    }

    [Theory]
    [InlineData("{{time}}", "{{time}}", true)]
    [InlineData("{{count}} / {{total}}", "{{count}} / {{total}}", true)]
    [InlineData("Last seen {{time}}", "Last seen {{time}}", false)]
    public void TextWithoutWordsMayStayAsItIs(string source, string translated, bool accepted)
    {
        Assert.Equal(accepted, TranslationSanity.RejectionReason(source, translated, "ru") is null);
    }
}
