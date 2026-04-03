using MonkeyNewsCollector.Application.Utilities;

namespace MonkeyNewsCollector.Tests;

public sealed class TitleNormalizerTests
{
    [Fact]
    public void Normalize_RemovesRepeatedWhitespaceAndPunctuation()
    {
        var normalized = TitleNormalizer.Normalize("Tesla!!!   shares   jump??");
        Assert.Equal("tesla shares jump", normalized);
    }
}
