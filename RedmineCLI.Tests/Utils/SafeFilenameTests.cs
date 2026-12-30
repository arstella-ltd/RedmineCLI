using FluentAssertions;

using RedmineCLI.Utils;

namespace RedmineCLI.Tests.Utils;

public class SafeFilenameTests
{
    [Theory]
    [InlineData("報告書.pdf", "報告書.pdf")]
    [InlineData("a..b.txt", "a..b.txt")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"..\..\Startup\evil.bat", "evil.bat")]
    [InlineData(@"C:\temp\a.txt", "a.txt")]
    [InlineData("a.txt:stream", "a.txtstream")]
    [InlineData("a\u001b[2Jb\u009b\n.txt", "a[2Jb.txt")]
    [InlineData("a.txt. . ", "a.txt")]
    [InlineData("..", "attachment")]
    [InlineData("dir/", "attachment")]
    [InlineData("", "attachment")]
    [InlineData(null, "attachment")]
    [InlineData("con", "_con")]
    [InlineData("NUL.tar.gz", "_NUL.tar.gz")]
    [InlineData("aux .txt", "_aux .txt")]
    [InlineData("COM1", "_COM1")]
    [InlineData("LPT9.txt", "_LPT9.txt")]
    [InlineData("COM¹", "_COM¹")]
    [InlineData("COM10", "COM10")]
    [InlineData("console.txt", "console.txt")]
    public void From_Should_ReturnNameInsideTheDirectory(string? filename, string expected)
    {
        SafeFilename.From(filename).Should().Be(expected);
    }
}
