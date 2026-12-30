using System.Text;

using RedmineCLI.Exceptions;

namespace RedmineCLI.Extensions;

/// <summary>
/// .cmd / .bat へ引数を渡す cmd.exe のコマンドラインを組み立てる。
/// バッチファイルは cmd.exe が引数を再解釈するため、ArgumentList の引用符処理では &amp; や % を安全に渡せない。
/// 規則は Rust 標準ライブラリの make_bat_command_line に合わせている。
/// </summary>
internal static class BatchCommandLine
{
    private const string UnquotedSymbols = "#$*+-./:?@\\_";

    /// <summary>cmd.exe に渡す引数文字列を返す</summary>
    internal static string Build(string scriptPath, IEnumerable<string> arguments)
    {
        // /e:ON は % の無効化に使う部分文字列展開、/v:OFF は ! の遅延展開の抑止、/d は AutoRun の抑止に必要
        var commandLine = new StringBuilder($"/e:ON /v:OFF /d /c \"\"{scriptPath}\"");
        foreach (var argument in arguments)
        {
            commandLine.Append(' ');
            Append(commandLine, argument);
        }

        return commandLine.Append('"').ToString();
    }

    private static void Append(StringBuilder commandLine, string argument)
    {
        if (argument.AsSpan().ContainsAny('\0', '\r', '\n'))
        {
            throw new ValidationException("Arguments for a .cmd or .bat extension must not contain line breaks.");
        }

        var quote = argument.Length == 0 || argument[^1] == '\\' ||
                    argument.Any(c => !char.IsAsciiLetterOrDigit(c) && !UnquotedSymbols.Contains(c));
        if (quote)
            commandLine.Append('"');

        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else
            {
                if (c == '"')
                    commandLine.Append('\\', backslashes).Append('"');
                else if (c == '%')
                    commandLine.Append("%%cd:~,"); // 空文字列に展開される変数参照を挟み、%NAME% の展開を防ぐ
                backslashes = 0;
            }

            commandLine.Append(c);
        }

        if (quote)
            commandLine.Append('\\', backslashes).Append('"');
    }
}
