using System.Text;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nebra.LPS;

/// <summary>
/// Changes to the text of one file, given as offsets into it, which a caller can look at applied
/// before handing them to the editor. Changes at the same place become one, their texts in the
/// order they were added, since editors do not agree on what two of them mean.
/// </summary>
public sealed class SourceEdit(AnalysisResult result)
{
    private readonly List<(int Start, int End, string NewText)> _changes = [];

    public bool IsEmpty => _changes.Count == 0;

    public SourceEdit Replace(int start, int end, string newText)
    {
        var index = _changes.FindIndex(change => change.Start == start);
        if (index < 0) _changes.Add((start, end, newText));
        else _changes[index] = (start, Math.Max(end, _changes[index].End), _changes[index].NewText + newText);
        return this;
    }

    public SourceEdit Insert(int offset, string newText) => Replace(offset, offset, newText);

    public SourceEdit Remove(int start, int end) => Replace(start, end, string.Empty);

    /// <summary>The text of the file with every change made.</summary>
    public string Apply()
    {
        var text = new StringBuilder(result.SourceText);
        foreach (var (start, end, newText) in _changes.OrderByDescending(change => change.Start))
        {
            text.Remove(start, end - start).Insert(start, newText);
        }

        return text.ToString();
    }

    /// <summary>The changes written out, which tells two edits of the same file apart.</summary>
    public override string ToString() => string.Join("\n", _changes.Select(change => $"{change.Start}-{change.End}: {change.NewText}"));

    public List<TextEdit> ToTextEdits()
    {
        return _changes
            .OrderBy(change => change.Start)
            .Select(change => new TextEdit
            {
                Range = new Range(SourceText.PositionAt(result.SourceText, change.Start), SourceText.PositionAt(result.SourceText, change.End)),
                NewText = change.NewText
            })
            .ToList();
    }

    public WorkspaceEdit ToWorkspaceEdit()
    {
        return new WorkspaceEdit
        {
            Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>> { [DocumentUri.Parse(result.Uri)] = ToTextEdits() }
        };
    }
}
