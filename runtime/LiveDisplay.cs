namespace Nebra.Runtime;

/// <summary>
/// Something on the terminal that is drawn again and again in the same place, such as a spinner or
/// a list to choose from. However the program ends, what is written next begins below it and the
/// cursor is visible again.
/// </summary>
internal sealed class LiveDisplay : IDisposable
{
    private static readonly Lock Gate = new();
    private static readonly List<LiveDisplay> Shown = [];
    private static TerminationHandler? _termination;

    private readonly string _ending;
    private readonly bool _hidesCursor;

    /// <param name="ending">What moves from where the cursor is after drawing to the start of the line below.</param>
    /// <param name="hidesCursor">Whether the cursor would be in the way.</param>
    public LiveDisplay(string ending, bool hidesCursor)
    {
        _ending = ending;
        _hidesCursor = hidesCursor;
        lock (Gate)
        {
            _termination ??= new TerminationHandler(LeaveAll);
            Shown.Add(this);
            if (hidesCursor) Console.CursorVisible = false;
        }
    }

    /// <summary>Draws <paramref name="text"/>, unless the display was left already.</summary>
    public void Draw(string text)
    {
        lock (Gate)
        {
            if (Shown.Contains(this)) Console.Write(text);
        }
    }

    /// <summary>Leaves the display with <paramref name="text"/> as what remains of it.</summary>
    public void Finish(string text)
    {
        lock (Gate) Leave(text);
    }

    /// <summary>Leaves the display as it is, unless that was done already.</summary>
    public void Dispose()
    {
        lock (Gate)
        {
            if (Shown.Contains(this)) Leave(_ending);
        }
    }

    /// <summary>Leaves every display as it is, because the program ends or somebody else writes now.</summary>
    public static void LeaveAll()
    {
        lock (Gate)
        {
            while (Shown.Count > 0) Shown[^1].Leave(Shown.Count > 1 ? "" : Shown[0]._ending);
        }
    }

    private void Leave(string text)
    {
        Shown.Remove(this);
        Console.Write(text);
        if (_hidesCursor && !Shown.Exists(display => display._hidesCursor)) Console.CursorVisible = true;
    }
}
