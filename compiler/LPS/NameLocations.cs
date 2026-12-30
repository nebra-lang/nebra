using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS;

/// <summary>Turns places in the sources into the locations the protocol knows.</summary>
public static class NameLocations
{
    /// <summary>The location of <paramref name="occurrence"/>.</summary>
    public static Location Of(Occurrence occurrence)
    {
        return new Location
        {
            Uri = DocumentUri.Parse(occurrence.File.Uri),
            Range = NebraWorkspace.SpanToRange(occurrence.Span)
        };
    }

    /// <summary>
    /// The location of the name <paramref name="declaration"/>, or null when it is written in a
    /// library of the compiler, which has no file to open.
    /// </summary>
    public static Location? Of(WorkspaceSnapshot snapshot, NameRef declaration)
    {
        var file = declaration.Span.File;
        if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return null;

        var uri = snapshot.GetResult(file)?.Uri;
        if (uri == null && !File.Exists(file)) return null;

        return new Location
        {
            Uri = uri == null ? DocumentUri.FromFileSystemPath(file) : DocumentUri.Parse(uri),
            Range = NebraWorkspace.SpanToRange(declaration.Span)
        };
    }
}
