using System.Collections.Immutable;
using Nebra.Compiler.Codegen;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Follows every way through the statements of a function: which of them can run, whether its
    /// end can be reached, and which of the <paramref name="tracked"/> places hold a value at each
    /// point. The checks for a missing return, for unreachable code, for guard clauses and for
    /// values that are never set all ask here, so they agree with each other.
    /// <para>
    /// The places with a value stand for a point of the function. No set at all means that no way
    /// leads there.
    /// </para>
    /// </summary>
    private sealed class ControlFlow(Func<Expr, bool> neverReturns, Func<Stmt, bool> handlesEveryCase, IReadOnlySet<AccessPath> tracked)
    {
        /// <summary>A loop being followed, with what holds where a <c>break</c> or a <c>continue</c> leaves its body.</summary>
        private sealed class Loop
        {
            public ImmutableHashSet<AccessPath>? AtBreak { get; set; }

            public ImmutableHashSet<AccessPath>? AtContinue { get; set; }
        }

        /// <summary>A label of a block being followed, with what holds where a <c>goto</c> reaches it.</summary>
        private sealed class Label
        {
            public ImmutableHashSet<AccessPath>? AtJump { get; set; }

            /// <summary>What <see cref="AtJump"/> was when the statements behind the label were followed.</summary>
            public ImmutableHashSet<AccessPath>? Followed { get; set; }
        }

        private readonly List<(Stmt Cause, Stmt Statement)> _unreachable = [];
        private readonly List<NameExpr> _unset = [];
        private readonly Stack<Loop> _loops = new();
        private readonly Stack<Dictionary<string, Label>> _labels = new();
        private ImmutableHashSet<AccessPath>? _atReturn;
        private ImmutableHashSet<AccessPath>? _atEnd;

        /// <summary>Whether the statements can run to their end without a <c>return</c>, a jump or an error leaving them.</summary>
        public bool ReachesEnd => _atEnd != null;

        /// <summary>
        /// The first statement of each stretch no way leads to, with the statement before it that
        /// nothing passes. What follows a match that handles every value without a default branch
        /// is left out, since it guards against values the types do not know of.
        /// </summary>
        public IReadOnlyList<(Stmt Cause, Stmt Statement)> Unreachable => _unreachable;

        /// <summary>The reads of tracked variables that a way without a value leads to.</summary>
        public IReadOnlyList<NameExpr> Unset => _unset;

        /// <summary>The tracked places that hold a value on every way out of the function.</summary>
        public IReadOnlySet<AccessPath> SetOnEveryWay => (IReadOnlySet<AccessPath>?)Join(_atEnd, _atReturn) ?? tracked;

        public ControlFlow Follow(List<Stmt> body, ReturnStmt? tail = null)
        {
            _atEnd = FollowBlock(body, [], tail);
            return this;
        }

        private static ImmutableHashSet<AccessPath>? Join(ImmutableHashSet<AccessPath>? first, ImmutableHashSet<AccessPath>? second)
        {
            if (first == null) return second;
            if (second == null || ReferenceEquals(first, second)) return first;
            return first.Intersect(second);
        }

        private static bool AreSame(ImmutableHashSet<AccessPath>? first, ImmutableHashSet<AccessPath>? second) =>
            first == null || second == null ? first == second : first.SetEquals(second);

        /// <summary>
        /// Follows a block and returns what holds at its end. A <c>goto</c> to a label above it may
        /// show that more ways lead there than were followed, so the block is followed again then.
        /// </summary>
        private ImmutableHashSet<AccessPath>? FollowBlock(List<Stmt> statements, ImmutableHashSet<AccessPath> places, Stmt? tail = null)
        {
            if (!statements.Any(statement => statement is LabelStmt)) return FollowStatements(statements, places, tail);

            var labels = new Dictionary<string, Label>(StringComparer.Ordinal);
            foreach (var label in statements.OfType<LabelStmt>()) labels.TryAdd(label.Name.Name, new Label());

            _labels.Push(labels);
            while (true)
            {
                var (unreachable, unset) = (_unreachable.Count, _unset.Count);
                var end = FollowStatements(statements, places, tail);
                if (labels.Values.All(label => AreSame(label.AtJump, label.Followed)))
                {
                    _labels.Pop();
                    return end;
                }

                _unreachable.RemoveRange(unreachable, _unreachable.Count - unreachable);
                _unset.RemoveRange(unset, _unset.Count - unset);
            }
        }

        private ImmutableHashSet<AccessPath>? FollowStatements(List<Stmt> statements, ImmutableHashSet<AccessPath>? places, Stmt? tail)
        {
            Stmt? cause = null;
            foreach (var statement in tail == null ? statements : statements.Append(tail))
            {
                if (statement is LabelStmt { Name.Name: var name })
                {
                    var label = _labels.Peek()[name];
                    label.Followed = label.AtJump;
                    places = Join(places, label.AtJump);
                }
                else if (places != null)
                {
                    places = FollowStatement(statement, places);
                    if (places == null) cause = statement;
                }
                else if (cause != null && statement != null)
                {
                    if (!TrustsTypes(cause)) _unreachable.Add((cause, statement));
                    cause = null;
                }
            }

            return places;
        }

        private ImmutableHashSet<AccessPath>? FollowStatement(Stmt statement, ImmutableHashSet<AccessPath> places)
        {
            switch (statement)
            {
                case ExportStmt export:
                    return FollowStatement(export.Declaration, places);
                case LocalDecl local:
                    if (tracked.Count == 0) return places;
                    Read(local.Values, places);
                    return places.Except(local.Variables.Select(variable => new SymPath(variable.Name.Sym)));
                case FunctionDecl { NamePath: [var name], MethodName: null }:
                    return Set(new SymPath(name.Sym), places);
                case AssignStmt assignment:
                    return FollowAssignment(assignment, places);
                case ExprStmt expression:
                    Read(expression.Expression, places);
                    return neverReturns(expression.Expression) ? null : places;
                case DeferStmt { Call: { } call }:
                    Read(call, places);
                    return places;
                case GuardStmt guard:
                    Read(guard.Condition, places);
                    Read(guard.ElseExpr, places);
                    _atReturn = Join(_atReturn, places);
                    return places;
                case ReturnStmt exit:
                    Read(exit.Values, places);
                    _atReturn = Join(_atReturn, places);
                    return null;
                case BreakStmt jump:
                    if (jump.Depth >= 1 && jump.Depth <= _loops.Count)
                    {
                        var target = _loops.ElementAt(jump.Depth - 1);
                        target.AtBreak = Join(target.AtBreak, places);
                    }
                    return null;
                case ContinueStmt:
                    if (_loops.TryPeek(out var innermost)) innermost.AtContinue = Join(innermost.AtContinue, places);
                    return null;
                case GotoStmt jump:
                    if (_labels.Select(labels => labels.GetValueOrDefault(jump.LabelName.Name)).FirstOrDefault(label => label != null) is { } reached)
                        reached.AtJump = Join(reached.AtJump, places);
                    return null;
                case DoBlockStmt block:
                    return FollowBlock(block.Body, places);
                case IfStmt branch:
                    return FollowIf(branch, places);
                case MatchStmt match:
                    return FollowMatch(match, places);
                case TryStmt attempt:
                    return FollowTry(attempt, places);
                case WhileStmt loop:
                {
                    Read(loop.Condition, places);
                    var body = FollowLoop(loop.Body, places, out _);
                    return IsAlwaysTrue(loop.Condition) ? body.AtBreak : Join(places, body.AtBreak);
                }
                case RepeatStmt loop:
                {
                    var body = FollowLoop(loop.Body, places, out var end);
                    var atCondition = Join(end, body.AtContinue);
                    if (atCondition != null) Read(loop.Condition, atCondition);
                    return IsAlwaysFalse(loop.Condition) ? body.AtBreak : Join(atCondition, body.AtBreak);
                }
                case NumericForStmt loop:
                    Read([loop.Start, loop.Limit], places);
                    Read(loop.Step, places);
                    return Join(places, FollowLoop(loop.Body, places, out _).AtBreak);
                case GenericForStmt loop:
                    Read(loop.Iterators, places);
                    return Join(places, FollowLoop(loop.Body, places, out _).AtBreak);
                default:
                    return places;
            }
        }

        private Loop FollowLoop(List<Stmt> body, ImmutableHashSet<AccessPath> places, out ImmutableHashSet<AccessPath>? end)
        {
            var loop = new Loop();
            _loops.Push(loop);
            end = FollowBlock(body, places);
            _loops.Pop();
            return loop;
        }

        private ImmutableHashSet<AccessPath> FollowAssignment(AssignStmt assignment, ImmutableHashSet<AccessPath> places)
        {
            Read(assignment.Values, places);
            var set = places;
            foreach (var target in assignment.Targets)
            {
                if (PlaceOf(target) is { } place && tracked.Contains(place)) set = Set(place, set);
                else Read(target, places);
            }

            return set;
        }

        private ImmutableHashSet<AccessPath>? FollowIf(IfStmt branch, ImmutableHashSet<AccessPath> places)
        {
            Read(branch.Condition, places);
            var end = FollowBlock(branch.Body, places);
            foreach (var clause in branch.ElseIfs)
            {
                Read(clause.Condition, places);
                end = Join(end, FollowBlock(clause.Body, places));
            }

            if (branch.ElseBody != null) return Join(end, FollowBlock(branch.ElseBody, places));
            return handlesEveryCase(branch) ? end : Join(end, places);
        }

        private ImmutableHashSet<AccessPath>? FollowMatch(MatchStmt match, ImmutableHashSet<AccessPath> places)
        {
            Read(match.Scrutinee, places);
            ImmutableHashSet<AccessPath>? end = null;
            foreach (var arm in match.Arms)
            {
                Read(arm.Pattern.ValueExpr, places);
                Read(arm.Guard, places);
                end = Join(end, FollowBlock(arm.Body, places));
            }

            return handlesEveryCase(match) ? end : Join(end, places);
        }

        /// <summary>
        /// Follows a try statement. An error may come before anything in the body ran, so nothing
        /// the body sets is sure in the catch and finally blocks, or behind a statement that
        /// ignores the error.
        /// </summary>
        private ImmutableHashSet<AccessPath>? FollowTry(TryStmt attempt, ImmutableHashSet<AccessPath> places)
        {
            var enclosing = _atReturn;
            _atReturn = null;

            var end = FollowBlock(attempt.Body, places);
            if (attempt.Catch != null) end = Join(end, FollowBlock(attempt.Catch.Body, places));
            else if (attempt.Finally == null) end = Join(end, places);

            var returned = _atReturn;
            _atReturn = enclosing;
            if (attempt.Finally != null)
            {
                var final = FollowBlock(attempt.Finally, places);
                if (final == null) return null;

                end = end?.Union(final);
                returned = returned?.Union(final);
            }

            _atReturn = Join(_atReturn, returned);
            return end;
        }

        private ImmutableHashSet<AccessPath> Set(AccessPath place, ImmutableHashSet<AccessPath> places) =>
            tracked.Contains(place) ? places.Add(place) : places;

        private void Read(IEnumerable<Expr> expressions, ImmutableHashSet<AccessPath> places)
        {
            foreach (var expression in expressions) Read(expression, places);
        }

        private void Read(Expr? expression, ImmutableHashSet<AccessPath> places)
        {
            if (tracked.Count == 0 || expression == null) return;

            _unset.AddRange(VariableUsage.OwnNodes(expression)
                .OfType<NameExpr>()
                .Where(name => PlaceOf(name) is { } place && tracked.Contains(place) && !places.Contains(place)));
        }

        /// <summary>The place <paramref name="target"/> names: a variable, or a field of one.</summary>
        private static AccessPath? PlaceOf(Expr target) => target switch
        {
            NameExpr name => new SymPath(name.Name.Sym),
            DotAccessExpr { Object: NameExpr owner } field => new FieldPath(new SymPath(owner.Name.Sym), field.FieldName.Name),
            _ => null,
        };

        private static bool TrustsTypes(Stmt statement) => statement switch
        {
            IfStmt branch => branch.ElseBody == null,
            MatchStmt match => !match.Arms.Exists(arm => arm is { Guard: null, Pattern.Kind: MatchPatternKind.Wildcard }),
            _ => false,
        };

        private static bool IsAlwaysTrue(Expr condition) =>
            Unparen(condition) is BoolLiteralExpr { Value: true } or NumberLiteralExpr or StringLiteralExpr;

        private static bool IsAlwaysFalse(Expr condition) => Unparen(condition) is BoolLiteralExpr { Value: false } or NilLiteralExpr;
    }
}
