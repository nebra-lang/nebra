using Nebra.PackageManager;
using Tomlyn;
using Tomlyn.Serialization;

namespace Nebra.Configuration.Converter;

internal sealed class LinkerKindConverter : TomlConverter<LinkerKind>
{
    public override LinkerKind Read(TomlReader reader)
    {
        var str = reader.GetString()?.ToLowerInvariant()?.Trim();
        var kind = str switch
        {
            "auto" => LinkerKind.Auto,
            "symlink" => LinkerKind.Symlink,
            "junction" => LinkerKind.Junction,
            "copy" => LinkerKind.Copy,
            _ => throw reader.CreateException($"invalid linker '{str}'. Expected: auto, symlink, junction, copy")
        };
        reader.Read();
        return kind;
    }

    public override void Write(TomlWriter writer, LinkerKind value)
    {
        writer.WriteStringValue(value switch
        {
            LinkerKind.Auto => "auto",
            LinkerKind.Symlink => "symlink",
            LinkerKind.Junction => "junction",
            LinkerKind.Copy => "copy",
            _ => throw new TomlException($"invalid linker enum value: '{value}'")
        });
    }
}
