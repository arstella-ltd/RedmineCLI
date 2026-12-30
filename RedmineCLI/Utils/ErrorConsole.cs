using Spectre.Console;

namespace RedmineCLI.Utils;

/// <summary>
/// エラーと警告を、API キーを取り除いて標準エラー出力へ書く。標準出力はコマンドの結果だけにする。
/// </summary>
public static class ErrorConsole
{
    /// <summary>テストで差し替える</summary>
    public static IAnsiConsole Console { get; set; } = CreateConsole();

    public static void Error(string message) => Console.MarkupLine($"[red]Error:[/] {Format(message)}");

    public static void Warning(string message) => Console.MarkupLine($"[yellow]Warning:[/] {Format(message)}");

    public static void Hint(string message) => Console.MarkupLine($"[dim]{Format(message)}[/]");

    // 制御文字を挟んだキーも取り除けるよう、制御文字を先に除く
    private static string Format(string message) => Markup.Escape(SecretRedactor.Redact(TerminalText.Sanitize(message)));

    private static IAnsiConsole CreateConsole()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(System.Console.Error) });

        // 端末でない場合の既定幅は 80 桁で、メッセージの途中に改行が入る
        if (System.Console.IsErrorRedirected)
            console.Profile.Width = 10_000;

        return console;
    }
}
