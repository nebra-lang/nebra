using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Code that is typed several times: a loop whose body assigns what was assumed about a place, and a value that is typed
/// before the type it is written for is known. The last time counts, so nothing may stay of those before.
/// </summary>
public sealed partial class InferTypesPass
{
    /// <summary>The fields that got the type of the value they are assigned, with the type they had before, in the order that happened.</summary>
    private readonly List<(PassContext Context, FieldPath Field, TypID Before)> _typedFields = [];

    /// <summary>How far the check has come, for <see cref="TakeBack"/>.</summary>
    private (int Diagnostics, int TypedFields) NoteState(PassContext pc) => (pc.Diag.Count, _typedFields.Count);

    /// <summary>Takes back what was found out since <paramref name="state"/>, apart from what typing the same code again replaces.</summary>
    private void TakeBack(PassContext pc, (int Diagnostics, int TypedFields) state)
    {
        pc.Diag.TakeBack(state.Diagnostics);
        for (var last = _typedFields.Count - 1; last >= state.TypedFields; last--)
        {
            var (context, field, before) = _typedFields[last];
            ReplaceField(context, field, before);
            _addedFields.Add(field);
            _typedFields.RemoveAt(last);
        }

        _probed.Clear();
        _checkedDefaults.Clear();
        _reportedPredicates.Clear();
    }

    /// <summary>Clears what an earlier look at <paramref name="expression"/> noted for the code generator. This one may come to something else.</summary>
    private static void ForgetMarks(Expr expression)
    {
        switch (expression)
        {
            case BinaryExpr binary:
                (binary.IsRange, binary.JoinsText, binary.CallsOperatorDirectly, binary.Extension) = (false, false, false, null);
                break;
            case UnaryExpr unary:
                unary.Extension = null;
                break;
            case NameExpr name:
                (name.CallsResolvedOverload, name.Called) = (false, null);
                break;
            case DotAccessExpr access:
                (access.OverloadName, access.Extension, access.Called) = (null, null, null);
                break;
            case IndexAccessExpr access:
                (access.Extension, access.Setter, access.UsesIndexOperator) = (null, null, false);
                break;
            case FunctionCallExpr call:
                (call.Extension, call.CallbackPosition) = (null, -1);
                break;
            case MethodCallExpr call:
                (call.Extension, call.OverloadName, call.CallbackPosition, call.Called) = (null, null, -1, null);
                break;
            case NewExpr creation:
                (creation.OverloadName, creation.Called) = (null, null);
                break;
            case SuperCallExpr call:
                (call.OverloadName, call.Called) = (null, null);
                break;
        }
    }
}
