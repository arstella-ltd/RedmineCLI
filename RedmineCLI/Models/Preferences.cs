using VYaml.Annotations;

namespace RedmineCLI.Models;

// 省略されたキーを既定値にするため、VYaml にはコンストラクターの既定引数を使わせる
[YamlObject(NamingConvention.SnakeCase)]
[method: YamlConstructor]
public partial class Preferences(
    string defaultFormat = "table",
    int pageSize = 30,
    bool useColors = true,
    string dateFormat = "yyyy-MM-dd HH:mm:ss",
    string timeFormat = "HH:mm:ss",
    TimeSettings? time = null)
{
    public string DefaultFormat { get; set; } = defaultFormat;
    public int PageSize { get; set; } = pageSize;
    public bool UseColors { get; set; } = useColors;
    public string DateFormat { get; set; } = dateFormat;
    public string? Editor { get; set; }
    public string TimeFormat { get; set; } = timeFormat;
    public TimeSettings Time { get; set; } = time ?? new();
}
