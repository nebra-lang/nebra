using Nebra.Configuration;

namespace Nebra.Compiler.Codegen;

public enum BitwiseStyle
{
    None,
    Operator,
    BitLib
}

public sealed class LuaFeatureSet
{
    public bool HasGoto { get; init; }
    public bool HasFloorDiv { get; init; }
    public bool HasBitwise { get; init; }
    public BitwiseStyle BitwiseStyle { get; init; }
    public bool HasIntegerType { get; init; }
    public bool HasContinue { get; init; }
    public bool HasConstLocal { get; init; }
    public bool HasCloseLocal { get; init; }
    public bool HasTableUnpack { get; init; }

    /// <summary>Whether a coroutine may yield from inside a <c>pcall</c>, which Lua 5.1 does not allow.</summary>
    public bool CanYieldAcrossPcall { get; init; } = true;

    /// <summary>Whether <c>#</c> calls the <c>__len</c> of a table, which Lua 5.1 and LuaJIT do not.</summary>
    public bool HasLengthMetamethod { get; init; } = true;

    /// <summary>Whether <c>pairs</c> calls the <c>__pairs</c> of its argument, which Lua 5.1 and LuaJIT do not.</summary>
    public bool HasPairsMetamethod { get; init; } = true;

    /// <summary>Whether <c>==</c> calls the <c>__eq</c> of either operand. Before Lua 5.3 both have to share it.</summary>
    public bool EqualityCallsAnyOperand { get; init; } = true;

    /// <summary>Whether <c>&lt;</c> calls the <c>__lt</c> of either operand. In Lua 5.1 and LuaJIT both have to share it.</summary>
    public bool OrderCallsAnyOperand { get; init; } = true;

    /// <summary>Whether a hexadecimal number may have a fraction or an exponent, which Lua 5.1 does not read.</summary>
    public bool HasHexadecimalFloats { get; init; } = true;

    /// <summary>Whether globals are fields of the variable <c>_ENV</c>, which then counts as one a function uses. Lua 5.1 and LuaJIT have none.</summary>
    public bool HasEnvironmentVariable { get; init; } = true;

    /// <summary>How many variables of the functions around it a function can use.</summary>
    public int MostUpvalues { get; init; } = 255;

    /// <summary>How many values a function can hold at once: its variables with the arguments of the calls it is about to make.</summary>
    public int MostValues { get; init; } = 254;

    /// <summary>How many values the function of a call takes while its arguments are evaluated.</summary>
    public int ValuesPerCall { get; init; } = 1;

    /// <summary>How many blocks, brackets and operators may stand inside of each other.</summary>
    public int MostLevels { get; init; } = 199;

    public static LuaFeatureSet For(LuaVersion version)
    {
        return version switch
        {
            LuaVersion.Lua51 => new LuaFeatureSet
            {
                HasHexadecimalFloats = false,
                HasEnvironmentVariable = false,
                MostUpvalues = 60,
                MostValues = 249,
                HasGoto = false,
                HasFloorDiv = false,
                HasBitwise = false,
                BitwiseStyle = BitwiseStyle.None,
                HasIntegerType = false,
                HasContinue = false,
                HasConstLocal = false,
                HasCloseLocal = false,
                HasTableUnpack = false,
                CanYieldAcrossPcall = false,
                HasLengthMetamethod = false,
                HasPairsMetamethod = false,
                EqualityCallsAnyOperand = false,
                OrderCallsAnyOperand = false,
            },
            LuaVersion.Lua52 => new LuaFeatureSet
            {
                MostValues = 249,
                HasGoto = true,
                HasFloorDiv = false,
                HasBitwise = false,
                BitwiseStyle = BitwiseStyle.None,
                HasIntegerType = false,
                HasContinue = false,
                HasConstLocal = false,
                HasCloseLocal = false,
                HasTableUnpack = true,
                EqualityCallsAnyOperand = false,
            },
            LuaVersion.Lua53 => new LuaFeatureSet
            {
                HasGoto = true,
                HasFloorDiv = true,
                HasBitwise = true,
                BitwiseStyle = BitwiseStyle.Operator,
                HasIntegerType = true,
                HasContinue = false,
                HasConstLocal = false,
                HasCloseLocal = false,
                HasTableUnpack = true,
            },
            LuaVersion.Lua54 => new LuaFeatureSet
            {
                MostLevels = 198,
                HasGoto = true,
                HasFloorDiv = true,
                HasBitwise = true,
                BitwiseStyle = BitwiseStyle.Operator,
                HasIntegerType = true,
                HasContinue = false,
                HasConstLocal = true,
                HasCloseLocal = true,
                HasTableUnpack = true,
            },
            LuaVersion.LuaJIT => new LuaFeatureSet
            {
                HasEnvironmentVariable = false,
                MostUpvalues = 60,
                MostValues = 249,
                ValuesPerCall = 2,
                HasGoto = true,
                HasFloorDiv = false,
                HasBitwise = true,
                BitwiseStyle = BitwiseStyle.BitLib,
                HasIntegerType = false,
                HasContinue = false,
                HasConstLocal = false,
                HasCloseLocal = false,
                HasTableUnpack = false,
                HasLengthMetamethod = false,
                HasPairsMetamethod = false,
                EqualityCallsAnyOperand = false,
                OrderCallsAnyOperand = false,
            },
            _ => For(LuaVersion.Lua54)
        };
    }
}
