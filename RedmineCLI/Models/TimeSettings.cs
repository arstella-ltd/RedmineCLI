using VYaml.Annotations;

namespace RedmineCLI.Models;

[YamlObject(NamingConvention.SnakeCase)]
[method: YamlConstructor]
public partial class TimeSettings(string format = "relative", string timezone = "system")
{
    public string Format { get; set; } = format; // relative | absolute | utc
    public string Timezone { get; set; } = timezone; // system | UTC | Asia/Tokyo など
}
