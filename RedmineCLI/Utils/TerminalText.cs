using System.Diagnostics.CodeAnalysis;

using Spectre.Console;

namespace RedmineCLI.Utils;

/// <summary>
/// サーバーが返した文字列から制御文字を除く。エスケープシーケンスで端末を操作されないようにするため。
/// </summary>
public static class TerminalText
{
    /// <summary>改行とタブ以外の制御文字 (C0、DEL、C1) を除く</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Sanitize(string? text) =>
        text != null && text.Any(IsUnsafe) ? string.Concat(text.Where(c => !IsUnsafe(c))) : text;

    /// <summary>1 行にし、制御文字を除き、Spectre.Console のマークアップとして解釈されないようにする</summary>
    public static string Escape(string? text) =>
        Markup.Escape(Sanitize((text ?? string.Empty).ReplaceLineEndings(" ").Replace('\t', ' ')));

    private static bool IsUnsafe(char c) => char.IsControl(c) && c is not ('\n' or '\t');
}
