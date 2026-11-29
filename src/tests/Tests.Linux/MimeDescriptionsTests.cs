using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public class MimeDescriptionsTests
{
    private const string PngXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <mime-type xmlns="http://www.freedesktop.org/standards/shared-mime-info" type="image/png">
          <comment>PNG image</comment>
          <comment xml:lang="de">PNG-Bild</comment>
          <comment xml:lang="fr">image PNG</comment>
          <comment xml:lang="pt_BR">Imagem PNG</comment>
          <generic-icon name="image-x-generic"/>
        </mime-type>
        """;

    [Theory]
    [InlineData(new[] { "de_DE", "de" }, "PNG-Bild")]
    [InlineData(new[] { "fr" }, "image PNG")]
    [InlineData(new[] { "pt_BR", "pt" }, "Imagem PNG")]
    [InlineData(new[] { "ja_JP", "ja" }, "PNG image")]
    [InlineData(new string[0], "PNG image")]
    public void Picks_the_users_language_or_the_untranslated_comment(string[] languages, string expected) =>
        Assert.Equal(expected, MimeDescriptions.Comment(PngXml, languages));

    [Fact]
    public void Languages_come_from_the_first_set_variable() =>
        Assert.Equal(["de_DE", "de", "fr"], MimeDescriptions.Languages(null, "", "de_DE.UTF-8@euro:fr", "en_US.UTF-8"));

    [Fact]
    public void Descriptions_start_with_a_capital() =>
        Assert.Equal(
            "Plain text document",
            new MimeDescriptions(_ => "<mime-type><comment>plain text document</comment></mime-type>", []).Describe("text/plain")
        );

    [Fact]
    public void C_locale_means_untranslated() => Assert.Empty(MimeDescriptions.Languages("C.UTF-8"));

    [Fact]
    public void Descriptions_are_cached_per_type()
    {
        int reads = 0;
        MimeDescriptions descriptions = new(_ => { reads++; return PngXml; }, ["de"]);

        Assert.Equal("PNG-Bild", descriptions.Describe("image/png"));
        Assert.Equal("PNG-Bild", descriptions.Describe("image/png"));
        Assert.Equal(1, reads);
        Assert.Null(new MimeDescriptions(_ => null, []).Describe("x/y"));
    }
}
