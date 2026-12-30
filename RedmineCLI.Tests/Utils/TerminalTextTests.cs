using FluentAssertions;

using RedmineCLI.Utils;

namespace RedmineCLI.Tests.Utils;

public class TerminalTextTests
{
    [Theory]
    [InlineData("件名\tA\nB", "件名\tA\nB")]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("\u001b[31mred\u001b]0;title\u0007\u009b2J\u007f\b", "[31mred]0;title2J")]
    [InlineData(null, null)]
    public void Sanitize_Should_RemoveControlCharactersExceptNewlineAndTab(string? text, string? expected)
    {
        TerminalText.Sanitize(text).Should().Be(expected);
    }

    [Fact]
    public void Escape_Should_ReturnSingleLineWithoutMarkup()
    {
        TerminalText.Escape("[red]a[/]\r\nb\tc\u001b").Should().Be("[[red]]a[[/]] b c");
    }
}
