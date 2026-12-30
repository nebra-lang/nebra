using System.Text;
using Nebra.Compiler.Annotations;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>How many members an enum may have for its values to be compared one by one.</summary>
    private const int ComparedMembers = 4;

    /// <summary>
    /// The Lua function testing whether a value has the shape of <paramref name="shape"/>, a
    /// contract, or an interface or table type of a field in one. Each lives in one table of the
    /// chunk, so they may refer to each other in any order, themselves included.
    /// </summary>
    private string ContractValidator(Type shape)
    {
        var validators = _gen.RequireHelper("contracts", name => $"local {name} = {{}}");
        var validator = _gen.RequireHelper($"contract_{shape.ID.Value}", name => ContractValidatorBody(validators, name, shape));
        return $"{validators}.{validator}";
    }

    private string ContractValidatorBody(string validators, string name, Type shape)
    {
        var contract = shape as InterfaceType;
        var members = contract == null ? [] : Type.BaseInterfacesOf(contract).Prepend(contract).ToList();
        var fields = shape is StructType structType
            ? structType.Fields.Where(field => !field.IsMeta).Select(field => (Name: field.Name.Name, field.Type)).ToList()
            : members.SelectMany(member => member.Fields).DistinctBy(field => field.Key).Select(field => (Name: field.Key, field.Value.Type)).ToList();
        var methods = members.SelectMany(member => member.Methods.Keys).Distinct().ToList();

        var body = new StringBuilder();
        body.Append($"{validators}.{name} = function(v)\n");
        body.Append($"  if {_gen.Global("type")}(v) ~= \"table\" then return false end\n");
        if (contract is { IsContract: true }) AppendFieldLimit(body, fields.Select(field => field.Name).Concat(methods).ToList());
        foreach (var (field, type) in fields) AppendContractField(body, field, type, contract?.RulesOf(field) ?? []);
        foreach (var method in methods)
            body.Append($"  if {_gen.Global("type")}(v[{LiteralValue.Of(method).Text}]) ~= \"function\" then return false end\n");

        body.Append("  return true\n");
        body.Append("end");
        return body.ToString();
    }

    private void AppendFieldLimit(StringBuilder body, List<string> names)
    {
        var others = names.Select(name => $"k ~= {LiteralValue.Of(name).Text}").ToList();
        body.Append(others.Count > 0
            ? $"  for k in {_gen.Global("pairs")}(v) do if {string.Join(" and ", others)} then return false end end\n"
            : $"  if {_gen.Global("next")}(v) ~= nil then return false end\n");
    }

    private void AppendContractField(StringBuilder body, string name, Type type, IReadOnlyList<ContractRule> rules)
    {
        var typeCheck = FieldCheck(type, "f");
        if (typeCheck == null && rules.Count == 0) return;

        body.Append("  do\n");
        body.Append($"    local f = v[{LiteralValue.Of(name).Text}]\n");
        if (typeCheck != null) body.Append($"    if not ({typeCheck}) then return false end\n");
        if (rules.Count > 0)
        {
            var conditions = string.Join(" and ", rules.Select(rule => $"({RuleCheck(rule, type)})"));
            body.Append($"    if f ~= nil and not ({conditions}) then return false end\n");
        }
        body.Append("  end\n");
    }

    /// <summary>The condition of a rule, after a test of the value where the type of the field promises nothing.</summary>
    private string RuleCheck(ContractRule rule, Type type)
    {
        if (type.Kind != TypeKind.PrimitiveAny) return rule.LuaCondition("f");

        var types = string.Join(" or ", rule.LuaTypes.Select(name => $"{_gen.Global("type")}(f) == \"{name}\""));
        return $"({types}) and {rule.LuaCondition("f")}";
    }

    /// <summary>
    /// A Lua condition testing that <paramref name="value"/>, a field of a contract, holds a
    /// <paramref name="type"/>, or <c>null</c> when nothing can be tested. A plain table may
    /// stand for an interface, so there its members count and not what its class implements.
    /// </summary>
    private string? FieldCheck(Type type, string value)
    {
        switch (type)
        {
            case UnionType union:
            {
                var checks = union.Types.Select(member => FieldCheck(member, value)).Distinct().ToList();
                if (checks.Any(check => check == null)) return null;
                return checks is [{ } only] ? only : "(" + string.Join(" or ", checks) + ")";
            }
            case ClassType { NearestIsTemplate: { } template } host:
                return host.IsCompiledFromSource ? null : ExpandIsTemplate(template, value, host.Name).ToString();
            case InterfaceType { IsTemplate: { } template } templated:
                return ExpandIsTemplate(template, value, templated.Name).ToString();
            case ClassType { IsCompiledFromSource: true }:
            case InterfaceType { IsContract: true }:
                return RuntimeCheck(type, value, precise: true);
            case InterfaceType:
            case StructType:
                return $"{ContractValidator(type)}({value})";
            case EnumType { IsDeclared: false } enumeration:
                return EnumCheck(enumeration, value);
            default:
                return RuntimeCheck(type, value, precise: false, testsLiterals: true);
        }
    }

    private string EnumCheck(EnumType enumeration, string value)
    {
        var values = enumeration.Members.Select(member => ConstantText(member.Value)).Distinct().ToList();
        if (values.Count <= ComparedMembers) return values.Count == 0 ? "false" : "(" + string.Join(" or ", values.Select(member => $"{value} == {member}")) + ")";

        var table = _gen.RequireHelper($"values_{enumeration.ID.Value}",
            name => $"local {name} = {{ {string.Join(", ", values.Select(member => $"[{member}] = true"))} }}");
        return $"{table}[{value}]";
    }
}
