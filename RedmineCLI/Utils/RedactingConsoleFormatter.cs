using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace RedmineCLI.Utils;

/// <summary>
/// メッセージと例外から API キーを取り除いて、--verbose のログを書く
/// </summary>
public sealed class RedactingConsoleFormatter() : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "redacting";

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter(logEntry.State, logEntry.Exception);
        textWriter.WriteLine($"{logEntry.LogLevel}: {logEntry.Category}: {SecretRedactor.Redact(TerminalText.Sanitize(message))}");

        if (logEntry.Exception != null)
            textWriter.WriteLine(SecretRedactor.Redact(TerminalText.Sanitize(logEntry.Exception.ToString())));
    }
}
