namespace RedmineCLI.Models;

/// <summary>
/// 設定の内容。config.yml の形式は <see cref="ConfigFile"/> が定める。API キーなどの秘密情報は含めない。
/// </summary>
public class Config
{
    // 省略されたキーには null が渡るため、既定値に置き換える
    public string CurrentProfile { get; set => field = value ?? "default"; } = "default";
    public Dictionary<string, Profile> Profiles { get; set => field = value ?? new(); } = new();
    public Preferences Preferences { get; set => field = value ?? new(); } = new();
}
