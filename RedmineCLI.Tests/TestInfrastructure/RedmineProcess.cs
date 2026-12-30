using System.Diagnostics;
using System.Text;

namespace RedmineCLI.Tests.TestInfrastructure;

/// <summary>
/// ビルドした redmine を、専用の設定フォルダーを使う別プロセスとして実行する
/// </summary>
public sealed class RedmineProcess : IDisposable
{
    public string ConfigDirectory { get; } = Directory.CreateTempSubdirectory("redmine-test-").FullName;

    /// <summary>null の変数は、子プロセスの環境から取り除く</summary>
    public Dictionary<string, string?> Environment { get; } = new()
    {
        ["REDMINE_URL"] = null,
        ["REDMINE_API_KEY"] = null
    };

    public string ConfigFile => Path.Combine(ConfigDirectory, "config.yml");

    public async Task<Result> RunAsync(string[] arguments, string input = "")
    {
        var startInfo = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "redmine.dll"), .. arguments])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.Environment["REDMINE_CONFIG_DIR"] = ConfigDirectory;
        foreach (var (name, value) in Environment)
        {
            if (value == null)
                startInfo.Environment.Remove(name);
            else
                startInfo.Environment[name] = value;
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        return new Result(process.ExitCode, await output, await error);
    }

    public void Dispose()
    {
        if (File.Exists(ConfigFile))
            File.SetAttributes(ConfigFile, FileAttributes.Normal);
        Directory.Delete(ConfigDirectory, recursive: true);
    }

    public sealed record Result(int ExitCode, string Output, string Error);
}
