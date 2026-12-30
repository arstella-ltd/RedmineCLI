using System.Text;

using Spectre.Console;

namespace RedmineCLI.Utils;

/// <summary>
/// 標準出力を UTF-8 にし、パイプやファイルへの出力では行を折り返さない。破棄するとコードページを元に戻す。
/// </summary>
public sealed class Utf8ConsoleOutput : IDisposable
{
    // 端末でない場合の既定幅は 80 桁で、表と本文の途中に改行が入る
    private const int RedirectedWidth = 1_000_000;

    // Windows のコードページは、終了後も同じコンソールを使う他のプログラムに影響する
    private readonly Encoding? _original = OperatingSystem.IsWindows() ? Console.OutputEncoding : null;

    public Utf8ConsoleOutput()
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        if (Console.IsOutputRedirected)
            AnsiConsole.Profile.Width = RedirectedWidth;
    }

    public void Dispose()
    {
        if (_original != null && _original.CodePage != Encoding.UTF8.CodePage)
            Console.OutputEncoding = _original;
    }
}
