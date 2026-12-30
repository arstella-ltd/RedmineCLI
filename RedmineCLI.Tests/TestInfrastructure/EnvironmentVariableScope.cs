namespace RedmineCLI.Tests.TestInfrastructure;

/// <summary>
/// 環境変数を一時的に変更し、破棄時に元へ戻す
/// </summary>
public sealed class EnvironmentVariableScope : IDisposable
{
    private readonly string _name;
    private readonly string? _original;

    public EnvironmentVariableScope(string name, string? value)
    {
        _name = name;
        _original = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose() => Environment.SetEnvironmentVariable(_name, _original);
}
