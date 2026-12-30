namespace Nebra.Compiler.Codegen;

/// <summary>
/// Follows how deep blocks, brackets and operators stand inside of each other in generated Lua, the
/// way the parser of Lua counts them: a level for every open block, one for the expression of a statement,
/// one for every open bracket and one for every operator whose right side is not complete.
/// </summary>
internal sealed class LuaNesting
{
    private const int UnaryPriority = 12;

    private sealed class Frame(bool isBlock)
    {
        public bool IsBlock => isBlock;
        public bool HasExpression { get; set; }

        /// <summary>How tight the operators bind that wait for their right side, the last one innermost.</summary>
        public Stack<int> Operators { get; } = [];
    }

    private readonly Stack<Frame> _frames = [];
    private int _level;

    private LuaNesting() => Open(isBlock: true);

    /// <summary>The line of the first of <paramref name="tokens"/> that is more than <paramref name="most"/> levels deep, if any.</summary>
    public static int? Find(List<LuaToken> tokens, int most)
    {
        var nesting = new LuaNesting();
        var previous = default(LuaToken);
        for (var position = 0; position < tokens.Count; position++)
        {
            var token = tokens[position];
            nesting.Read(token, previous);
            if (nesting._level > most) return token.Line;

            if (token.Text == "function")
            {
                while (tokens[position].Text != ")" && tokens[position].Kind != LuaTokenKind.End) position++;
                nesting.Open(isBlock: true);
            }

            previous = tokens[position];
        }

        return null;
    }

    private void Read(LuaToken token, LuaToken previous)
    {
        var frame = _frames.Peek();
        if (frame.IsBlock && previous.EndsValue && (token.Kind == LuaTokenKind.Name || token.Text == "function")) EndExpression();

        switch (token.Text)
        {
            case "local" or "goto" or "break" or "for" or "::":
                EndExpression();
                break;
            case "return" or "if" or "while" or "in" or "=":
                StartExpression();
                break;
            case "elseif" or "until":
                Close();
                StartExpression();
                break;
            case "do" or "then" or "repeat":
                EndExpression();
                Open(isBlock: true);
                break;
            case "else":
                Close();
                Open(isBlock: true);
                break;
            case "(" or "[" or "{":
                Open(isBlock: false);
                break;
            case "end" or ")" or "]" or "}":
                Close();
                break;
            case "," or ";":
                DropOperators(0);
                if (token.Text == ";" && frame.IsBlock) EndExpression();
                break;
            case "not" or "#":
                AddOperator(UnaryPriority);
                break;
            case "-" or "~" when !previous.EndsValue:
                AddOperator(UnaryPriority);
                break;
            case var text when PrioritiesOf(text) is var (left, right):
                DropOperators(left);
                AddOperator(right);
                break;
        }
    }

    /// <summary>How tight an operator binds to what stands left and right of it.</summary>
    private static (int Left, int Right)? PrioritiesOf(string text) => text switch
    {
        "or" => (1, 1),
        "and" => (2, 2),
        "<" or ">" or "<=" or ">=" or "~=" or "==" => (3, 3),
        "|" => (4, 4),
        "~" => (5, 5),
        "&" => (6, 6),
        "<<" or ">>" => (7, 7),
        ".." => (9, 8),
        "+" or "-" => (10, 10),
        "*" or "/" or "//" or "%" => (11, 11),
        "^" => (14, 13),
        _ => null,
    };

    private void Open(bool isBlock)
    {
        _frames.Push(new Frame(isBlock));
        _level++;
    }

    private void Close()
    {
        if (_frames.Count == 1) return;

        DropOperators(0);
        if (_frames.Pop().HasExpression) _level--;
        _level--;
    }

    private void StartExpression()
    {
        DropOperators(0);
        var frame = _frames.Peek();
        if (!frame.IsBlock || frame.HasExpression) return;

        frame.HasExpression = true;
        _level++;
    }

    private void EndExpression()
    {
        DropOperators(0);
        var frame = _frames.Peek();
        if (!frame.HasExpression) return;

        frame.HasExpression = false;
        _level--;
    }

    private void AddOperator(int right)
    {
        _frames.Peek().Operators.Push(right);
        _level++;
    }

    /// <summary>Completes the operators that bind at least as tight as one of <paramref name="priority"/> behind their right side.</summary>
    private void DropOperators(int priority)
    {
        var operators = _frames.Peek().Operators;
        while (operators.TryPeek(out var right) && right >= priority)
        {
            operators.Pop();
            _level--;
        }
    }
}
