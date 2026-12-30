using System.ComponentModel;
using System.Diagnostics;

namespace RedmineCLI.Credentials;

/// <summary>
/// キーリングを操作する外部コマンドを実行する。引数は他のプロセスから見えるため、API キーは標準入力で渡す。
/// </summary>
internal static class KeyringCommand
{
    internal sealed record Result(int ExitCode, string Output, string Error);

    internal static Result Run(string fileName, string missingHint, string? input, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            using var process = Process.Start(startInfo)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();

            if (input != null)
                process.StandardInput.Write(input);
            process.StandardInput.Close();

            process.WaitForExit();
            return new Result(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult().Trim());
        }
        catch (Win32Exception ex)
        {
            throw new ApiKeyStoreException($"Could not run '{fileName}'. {missingHint}", ex);
        }
        catch (IOException ex)
        {
            throw new ApiKeyStoreException($"'{fileName}' stopped before it read its input.", ex);
        }
    }
}
