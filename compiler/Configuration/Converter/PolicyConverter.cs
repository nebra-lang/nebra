using Tomlyn;
using Tomlyn.Serialization;

namespace Nebra.Configuration.Converter;

internal sealed class PolicyConverter : TomlConverter<Policy>
{
    public override Policy Read(TomlReader reader)
    {
        var str = reader.GetString()?.ToLowerInvariant()?.Trim();
        var policy = str switch
        {
            "optional" => Policy.Optional,
            "required" => Policy.Required,
            "forbidden" => Policy.Forbidden,
            _ => throw reader.CreateException($"Invalid policy string: '{str}'. Supported policies are: optional, required, forbidden")
        };
        reader.Read();
        return policy;
    }

    public override void Write(TomlWriter writer, Policy value)
    {
        writer.WriteStringValue(value switch
        {
            Policy.Optional => "optional",
            Policy.Required => "required",
            Policy.Forbidden => "forbidden",
            _ => throw new TomlException($"Invalid policy enum value: '{value}'. Supported policies are: optional, required, forbidden")
        });
    }
}