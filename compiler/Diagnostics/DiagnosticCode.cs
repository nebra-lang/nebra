namespace Nebra.Diagnostics;

/// <summary>
/// The actual diagnotics of the compiler. Each diagnostic has a code that is used to identify the specific diagnostic.
/// This code is used to provide more information about the diagnostic, such as a description of the issue and potential fixes.
/// This enum should set specific enum values instead of relying on the default values, as the values are used to identify the specific diagnostic and should not change.
/// </summary>
public enum DiagnosticCode
{
    #region Internal

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Internal)]
    [Format("Preparsing did not return a valid HIR file")]
    ErrPreparsingFailed = -0x0001,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Internal)]
    [Format("Declaring symbol {0} in non-existing scope {1} is not allowed")]
    ErrDeclaringInNonExistingScope = -0x0002,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Internal)]
    [Format("Declaring non-existing symbol {0} ({1}) is not allowed")]
    ErrDeclaringNonExistingSymbol = -0x0003,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Internal)]
    [Format("Looking up symbol {0} in non-existing scope {1} is not allowed")]
    ErrLookingUpInNonExistingScope = -0x0004,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Internal)]
    [Format("the compiler failed on this version of the file: {0}")]
    [Help("this is a mistake in the compiler, please report it with the code; the editor goes on with the last version it could read")]
    ErrCompilerFailed = -0x0005,

    #endregion

    #region Syntax

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("unexpected end of file")]
    ErrUnexpectedEOF = 0x0001,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("{0}")]
    ErrUnexpectedToken = 0x0002,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("unexpected character `{0}`")]
    ErrLexerUndefinedToken = 0x0005,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("Invalid operator: {0}")]
    ErrInvalidOperator = 0x0003,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("this {0} is not closed")]
    ErrUnclosedText = 0x0007,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("{0}")]
    ErrInvalidEscape = 0x0008,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("the code is nested too deeply here")]
    [Help("move a part of it into a variable or a function of its own")]
    ErrNestedTooDeeply = 0x0009,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("a local has no attribute '<{0}>'")]
    [Help("the attributes are '<const>' and '<close>'")]
    ErrUnknownAttribute = 0x000A,

    #endregion
    
    #region Semantic
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Symbol '{0}' is already declared in this scope")]
    ErrRedeclaration = 0x1001,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("cannot find '{0}' in this scope")]
    [Help("declare '{0}', import it from another module, or check for a typo")]
    ErrUndeclaredSymbol = 0x1002,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Top-level cycles are not allowed, but '{0}' is part of a cycle")]
    ErrTopLevelCycle = 0x1003,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("{0}")]
    [Help("'break' and 'continue' work in the body of a while, repeat or for loop, in the function the loop is in")]
    ErrInvalidControlFlowDepth = 0x1004,
    
    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Code is unreachable and will never be executed")]
    WrnUnreachableCode = 0x1005,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("String interpolation is disabled in the configuration. Enable [code] string_interpolation = true to use backtick strings.")]
    ErrStringInterpolationDisabled = 0x1006,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Code is unreachable: the preceding call to '{0}' returns 'never'")]
    [Help("remove the dead code, or move it before the diverging call")]
    ErrUnreachableAfterNever = 0x1007,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'break {0}' needs 'goto', which the '{1}' target does not have")]
    [Help("restructure the loops, or raise the target to a Lua version with 'goto'")]
    ErrMultiLevelBreakUnsupported = 0x1008,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Bitwise operators are not available on the '{0}' target")]
    [Help("raise the target to a Lua version with bitwise operators, or use the LuaJIT target where they lower to the 'bit' library")]
    ErrBitwiseUnsupported = 0x1009,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is imported with 'import type' and can only be used as a type")]
    [Help("import it without 'type' to use its value at runtime")]
    ErrTypeImportUsedAsValue = 0x100A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is part of the package '{1}', which is loaded at runtime from the global '{2}' that holds only its root module")]
    [Help("import from '{1}' instead, or use 'import type' for types")]
    ErrRuntimeGlobalSubpath = 0x100B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'defer' can only be used inside a function")]
    [Help("a deferred call runs when its function returns; the top level of a module has none")]
    ErrDeferOutsideFunction = 0x100C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'defer' cannot be used in a constructor")]
    [Help("move the work into a method the constructor calls")]
    ErrDeferInConstructor = 0x100D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'defer' in an async function needs Lua 5.2 or later; the '{0}' target cannot suspend a function that defers")]
    [Help("raise the target, or defer outside the async function")]
    ErrDeferInAsyncOnLua51 = 0x100E,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'super:{0}()' can only be used in a method of a class that extends another")]
    ErrSuperMethodWithoutBase = 0x100F,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is already declared with the parameter types ({1})")]
    [Help("overloads must differ in the types of their parameters; a different return type is not enough")]
    ErrIndistinguishableOverload = 0x1010,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' already has a constructor taking these parameter types")]
    [Help("give the constructors different parameter types so a call can tell them apart")]
    ErrDuplicateConstructor = 0x1011,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'goto' is not available on the '{0}' target")]
    [Help("use a loop with 'break' or 'continue', or raise the target to a Lua version with 'goto'")]
    ErrGotoUnsupported = 0x1012,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the package of '{0}' ships no Lua for it, so loading it fails at runtime: there is no '{1}'")]
    [Help("a package is not compiled with the project that uses it; build the package so its output is there, or use 'import type' for types")]
    WrnPackageModuleWithoutLua = 0x1013,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' in 'globals' of nebra.toml {1}, so it declares nothing")]
    WrnGlobalsWithoutEffect = 0x1014,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' in [stdlib] disabled of nebra.toml is not part of the standard library")]
    [Help("name a global or package such as 'io', or a member such as 'string.dump'")]
    WrnUnknownStdlibName = 0x1015,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'require' reads the dot in '{0}' as a directory separator, so it does not find the module")]
    [Help("rename the file or directory without the dot, or set 'import_statement' to a loader that takes the path as it is")]
    WrnModuleNameWithDot = 0x1016,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("this `(` calls the value the line above ends with")]
    [Help("to start a new statement, end the line above with `;`; to call the value, write `(` on its line")]
    WrnCallOnNextLine = 0x1017,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("this `{{` is never closed, so it is part of the text")]
    [Help("write `}}` behind the expression, or `\\{{` for a brace that belongs to the text")]
    WrnUnclosedInterpolation = 0x1018,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the number '{0}' is not available on the '{1}' target")]
    [Help("only LuaJIT has 64-bit integers and imaginary numbers of this kind; write the number without its suffix, or set the target to 'jit'")]
    ErrNumberOfLuaJit = 0x1020,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the parameter '{0}' has no value yet where the default value of '{1}' is evaluated")]
    [Help("default values are filled in from left to right; use only the parameters in front of '{1}'")]
    ErrParameterWithoutValue = 0x1021,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'self' is not available in {0}: the object does not exist yet")]
    [Help("compute the value with a static function, or set it in the constructor after 'super(...)'")]
    ErrSelfBeforeInstance = 0x1022,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Syntax)]
    [Format("Alternative boolean operator '{0}' is disabled in the configuration. Enable [code] alt_boolean_operators = true to use it, or use '{1}' instead.")]
    ErrAltBooleanOperatorsDisabled = 0x0006,

    #endregion

    #region Type
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("expected '{0}', but got '{1}'")]
    [Help("write a value of type '{0}', adjust the annotation, or use 'as {0}' to assert the type")]
    ErrTypeMismatch = 0x2001,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("type '{0}' cannot be indexed")]
    ErrTypeNotIndexable = 0x2002,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("type '{0}' has no method '{1}'")]
    [Help("check the method name for a typo, or add it to '{0}' with an 'extend {0} ... end' block")]
    ErrNoSuchMethod = 0x2011,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("type '{0}' has no field '{1}'")]
    [Help("declare it in the class body, such as `{1}: <type>`")]
    ErrNoSuchField = 0x2012,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'self' is not available in {0}: it belongs to the class, not to an instance")]
    [Help("make it an instance method, or pass the instance in as a parameter")]
    ErrSelfOutsideInstance = 0x2013,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'any' is not allowed as a type, since 'allow_any' is off")]
    [Help("name the type, use a union or a type parameter, or set [rules] allow_any = true")]
    ErrAnyNotAllowed = 0x2014,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("The type of '{0}' is inferred as 'any', which is not allowed since 'allow_any' is off")]
    [Help("annotate it with its type, or set [rules] allow_any = true")]
    ErrInferredAnyNotAllowed = 0x2015,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("this function takes {0} argument(s), but {1} were supplied")]
    [Help("pass {0} argument(s), or make trailing parameters optional with '?' or a default value")]
    ErrFuncParamMismatch = 0x2004,
    
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Expression of type '{0}' is possibly nil")]
    [Help("check for nil first, or give a value to use instead with '??'")]
    ErrPossiblyNil = 0x2006,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Non-exhaustive match on type '{0}': missing case(s) for {1}. Handle the missing case(s) explicitly.")]
    ErrNonExhaustiveMatch = 0x2007,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Invalid assignment target. Only variables, fields, and index expressions can be assigned to.")]
    ErrInvalidAssignTarget = 0x2008,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot assign to immutable variable '{0}'")]
    ErrAssignToImmutable = 0x2009,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot modify field of frozen table '{0}'")]
    [Help("with 'deep_freeze' nothing is assigned through an immutable local; hold the table in a 'local mut' to change it")]
    ErrModifyFrozenTable = 0x200A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'await' can only be used on function calls")]
    ErrAwaitNonCallable = 0x200B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'await' used on function '{0}' which has no callback parameter and is not async")]
    ErrAwaitNonAsync = 0x200C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'await' can only be used inside an 'async' function")]
    ErrAwaitOutsideAsync = 0x200D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("not all code paths return a '{0}'")]
    [Help("return a value from every branch, or make the return type nilable ('{0}?') or 'void'")]
    ErrMissingReturn = 0x200E,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Extension '{0}' is already defined on type '{1}'")]
    ErrDuplicateExtension = 0x200F,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Type predicate refers to '{0}', which is not a parameter of this function")]
    ErrUnknownPredicateParam = 0x2010,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("the extension '{0}' of '{1}' is declared in '{2}', which this file does not import")]
    [Help("import that module to use its extensions")]
    ErrExtensionNotImported = 0x2020,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("the extension '{0}' of '{1}' is local to '{2}'")]
    [Help("declare it with 'export extend' to use it in other modules")]
    ErrExtensionNotExported = 0x2021,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' already supports '{1}' with '{2}'; an extension cannot replace a built-in operator")]
    ErrExtensionReplacesOperator = 0x2022,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("an extension cannot declare a setter; '{0}' can only be read")]
    [Help("declare a method that takes the new value instead")]
    ErrExtensionSetter = 0x2023,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' can be read by index but not assigned to")]
    [Help("declare 'operator []=(key, value)' to support assignments by index")]
    ErrIndexWithoutAssignment = 0x2024,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Type)]
    [Format("this comparison {0}")]
    [Help("check the spelling of the value, or widen the type it is compared with")]
    WrnNeverEqual = 0x2030,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("cannot loop over a value of type '{0}'")]
    [Help("loop over 'pairs(table)', 'ipairs(list)', a range such as '1..10', an iterator function, or a value with an 'iterator()' method")]
    ErrNotIterable = 0x2031,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("the bound of type parameter '{0}' leads back to '{0}' itself")]
    [Help("bound it by a type, or leave the bound out")]
    ErrCyclicBound = 0x2032,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' is a method of the objects of '{1}', not of the class")]
    [Help("call it on an object, as in 'object:{0}()', or declare it 'static function {0}()'")]
    ErrInstanceMethodOnClass = 0x2033,
    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' may be read here before it has a value, but its type '{1}' does not allow nil")]
    [Help("give it a value where it is declared, assign it on every way that leads here, or make its type nullable with '?'")]
    ErrUsedBeforeValue = 0x2040,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("{0} cannot return a value")]
    [Help("leave it with a plain 'return'")]
    ErrCannotReturnValue = 0x2041,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' is async, so calling it gives no value")]
    [Help("write 'await' before the call, inside of an async function; or call it as a statement to not wait for it")]
    ErrMissingAwait = 0x2043,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'await' cannot call '{0}', which may be functions with a different number of parameters before the callback")]
    [Help("find out which one it is first, for example with 'is', or give the functions the same parameters")]
    ErrAwaitDifferentFunctions = 0x2050,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' calculates with this '{1}' as Lua does, which fails for text that is no number")]
    [Help("join text with '..', or find out first with 'is' which one the value is")]
    WrnCalculatesWithText = 0x2051,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' stands for the results of a function and cannot be the type of a single value")]
    [Help("name the type of the one value; several values can be kept in a table, such as '{{ x: number, y: number }}' or 'number[]'")]
    ErrResultsAsValue = 0x2052,

    #endregion

    #region Module

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Module '{0}' could not be found")]
    ErrModuleNotFound = 0x3001,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Symbol '{0}' is not exported from module '{1}'")]
    ErrSymbolNotExported = 0x3002,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Symbol '{0}' does not exist in module '{1}'")]
    ErrSymbolNotFound = 0x3003,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' lies outside of the source directory '{1}', so the build does not write it")]
    [Help("move the file below the source directory, or use 'import type' for types")]
    ErrModuleOutsideSource = 0x3004,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' cannot be imported: require(\"{0}\") returns the library of Lua that has this name")]
    ErrModuleHiddenByLibrary = 0x3005,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the runtime_global '{0}' is never set: {1}")]
    [Help("export what the package offers from the 'init.neb' of its source directory")]
    WrnRuntimeGlobalUnset = 0x3006,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("this file exports '{0}', which is lost when the file returns a value of its own")]
    [Help("export everything and drop the 'return', or return a table with all of it and drop 'export'; types can be exported beside a 'return'")]
    ErrReturnBesideExports = 0x3007,

    #endregion

    #region Class

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Class '{0}' does not implement interface member '{1}' from '{2}'")]
    ErrMissingInterfaceMember = 0x4001,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'super()' can only be used inside a constructor of a class that extends another class")]
    ErrSuperOutsideConstructor = 0x4002,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'new' can only be used with class types, but '{0}' is not a class")]
    ErrNewNonClass = 0x4003,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Class '{0}' does not have a constructor")]
    ErrNoConstructor = 0x4004,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot extend '{0}': it is not a class")]
    ErrExtendsNonClass = 0x4005,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot implement '{0}': it is not an interface")]
    ErrImplementsNonInterface = 0x4006,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Accessor must be 'get' or 'set', found '{0}'")]
    ErrInvalidAccessor = 0x4007,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Property '{0}' is read-only")]
    ErrWriteToReadonly = 0x4008,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Duplicate class member '{0}'")]
    ErrDuplicateClassMember = 0x4009,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the overload '{0}({1})' takes the same arguments at runtime as '{0}({2})'")]
    [Help("a function does not carry the types of its parameters at runtime, a table not those of its fields and a generic object not its type arguments; give one of the two another name")]
    ErrOverloadAlikeAtRuntime = 0x4078,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is the name of the Lua function holding an overload of '{1}'")]
    [Help("choose another name for the member")]
    ErrMemberNamedLikeOverload = 0x4079,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Constructor parameter count mismatch for class '{0}': expected {1}, but got {2}")]
    ErrConstructorParamMismatch = 0x400A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'super()' must be the first statement in a derived class constructor")]
    ErrSuperNotFirst = 0x400B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Derived class '{0}' constructor must call 'super()'")]
    ErrMissingSuperCall = 0x400C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot instantiate abstract class '{0}'")]
    ErrInstantiateAbstract = 0x400D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Non-abstract class '{0}' must implement abstract method '{1}' from '{2}'")]
    ErrMissingAbstractMember = 0x400E,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Abstract method '{0}' can only be declared in an abstract class")]
    ErrAbstractInNonAbstractClass = 0x400F,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Method '{0}' is marked 'override' but no matching method exists in parent class")]
    ErrOverrideNoParent = 0x4010,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot access protected member '{0}' of class '{1}' from outside the class hierarchy")]
    ErrProtectedAccess = 0x4011,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot access private member '{0}' of class '{1}' from outside the class")]
    [Help("private members, declared `local`, are reached only from the methods of the class declaring them; use `protected` to share one with subclasses")]
    ErrPrivateAccess = 0x402F,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' gets a default '{1}' from both '{2}' and '{3}'")]
    [Help("override the method in the class to choose or combine the defaults")]
    ErrAmbiguousDefaultMethod = 0x4030,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' cannot be used as a member name: {1}")]
    ErrReservedMemberName = 0x4031,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("{0} cannot declare type parameters")]
    ErrTypeParamsNotAllowed = 0x4032,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'operator {0}' declares {1} return values, but Lua passes on only the first value an operator returns")]
    ErrOperatorMultipleReturns = 0x4033,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the extension '{0}' of '{1}' is never used: '{1}' has a member '{0}' of its own, which always wins")]
    [Help("rename the extension")]
    WarnShadowedExtension = 0x4034,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the getter '{0}' is never read from a map: '.{0}' on a '{1}' reads the key '{0}'")]
    [Help("declare it as a method, which ':{0}()' calls on maps as well")]
    WarnGetterIsKey = 0x4098,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("cannot assign to {0}: a class and its methods cannot be replaced")]
    ErrAssignToClass = 0x4035,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("{0}")]
    ErrAccessorParameters = 0x4036,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' has a setter but no getter, so it can only be assigned")]
    [Help("declare 'get {0}()' to read it")]
    ErrWriteOnlyProperty = 0x4037,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is sealed and cannot be extended")]
    ErrSealedBase = 0x4038,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the constructor of '{0}' is local, so only '{0}' itself can create instances")]
    [Help("create instances through a static function of '{0}', such as a factory")]
    ErrLocalConstructor = 0x4039,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is created by its host through @overrideInherit, so it cannot declare {1}")]
    [Help("use plain methods instead")]
    ErrHostInheritedMember = 0x4047,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("no file matches the import '{0}'")]
    [Help("the path is relative to this file or the source root")]
    WarnGlobImportEmpty = 0x4048,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is a contract, which only describes plain tables, so a class cannot implement it")]
    [Help("use an interface to describe a class")]
    ErrImplementsContract = 0x4049,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("field '{0}' of contract '{1}' {2}")]
    ErrContractViolation = 0x404A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("@{0} {1}")]
    ErrContractRuleInvalid = 0x404B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("@{0} cannot be used on a field of type '{1}'")]
    ErrContractRuleType = 0x404C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Method '{0}' on class '{1}' is marked 'override' but takes ({2}), while class '{3}' declares it with ({4})")]
    [Help("an override takes the same parameter types, keeps optional ones optional and may only add optional ones; remove 'override' to add an overload instead")]
    ErrOverrideParameters = 0x404D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("The override of '{0}' on class '{1}' has the type '{2}', but class '{3}' declares '{4}'")]
    [Help("code using a '{3}' relies on '{4}', so the type of the override has to fit it")]
    ErrOverrideType = 0x404E,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Method '{0}' on class '{1}' and the {2} have to be both 'async' or neither")]
    [Help("a caller either awaits the method or does not, whichever class it gets")]
    ErrOverrideAsync = 0x404F,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the value of the enum member '{0}' must be a constant number or string")]
    ErrEnumValueNotConstant = 0x4050,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the enum member '{0}' needs a value, since the member before it has no number to count on from")]
    ErrEnumValueMissing = 0x4051,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is already a member of {1}")]
    ErrDuplicateMember = 0x4052,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'await' after a '<close>' variable needs Lua 5.2 or newer")]
    [Help("Lua {0} cannot yield across the pcall that closes the variable; await before it, or close it yourself")]
    ErrAwaitBeforeCloseOnLua51 = 0x4053,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'goto' cannot leave the scope of a '<close>' variable on the '{0}' target")]
    [Help("leave it with 'break', 'continue' or 'return', or set the target to Lua 5.4")]
    ErrGotoLeavesClose = 0x4054,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("{0} can only stand at the top level of a file")]
    [Help("move it out of the block or function around it")]
    ErrNotAtTopLevel = 0x4055,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'goto {0}' jumps into the scope of the local '{1}'")]
    [Help("declare the local above the 'goto', or put it and the code using it in a 'do' block")]
    ErrGotoIntoLocal = 0x4056,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'...' can only be used in a function that takes '...'")]
    [Help("add '...' to the parameters of the function around it, or pass the values it needs")]
    ErrVarargOutsideFunction = 0x4057,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("a declaration can hold only one '<close>' variable")]
    [Help("give '{0}' a 'local' statement of its own")]
    ErrSeveralClosed = 0x4058,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("{0} is one local variable too many: Lua allows 200 at once in a function")]
    [Help("move a part of the function into another one, or keep the values in a table")]
    ErrTooManyLocals = 0x4059,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is a {1} of '{2}', so '{3}' cannot declare a {4} of that name")]
    [Help("choose another name; an instance has one place for each name, whichever class declares it")]
    ErrInheritedMemberClash = 0x4060,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Field '{0}' on class '{1}' is '{2}', but class '{3}' declares '{4}'")]
    [Help("code using a '{3}' relies on '{4}'; a field declared again can only narrow the type")]
    ErrFieldRedeclaredWithOtherType = 0x4061,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is declared with '{1}' in the interface '{2}', so '{3}' has to implement it as {4}")]
    [Help("a 'method' is called with ':' and receives 'self', a 'function' is called with '.' and does not; change the interface if it uses the wrong one")]
    ErrInterfaceMemberKind = 0x4062,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is a {1} of the instances of '{2}', the class itself does not have it")]
    [Help("use it on an instance, or declare it 'static'")]
    ErrInstanceMemberOfClass = 0x4063,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' of '{1}' is declared with '{2}' and receives no 'self', so it is called with '.'")]
    [Help("write '{3}.{0}(...)'")]
    ErrFunctionCalledWithColon = 0x4064,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the extension '{0}' of '{1}' is exported by both '{2}' and '{3}', which this file imports")]
    [Help("import only one of them, or declare '{0}' in an 'extend' block of this file")]
    ErrAmbiguousExtension = 0x4065,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' is given the argument '{1}' twice")]
    ErrAnnotationArgRepeated = 0x4066,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Lua 5.1 and LuaJIT do not call '__gc' of a table, so this method never runs by itself")]
    [Help("release what the object holds with a `<close>` local, with `defer`, or with a method the caller runs")]
    WarnFinalizerNeverRuns = 0x4067,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("this function uses more than {0} variables of the code around it, the most this version of Lua allows")]
    [Help("keep some of them in a table, or pass them as arguments")]
    ErrTooManyUpvalues = 0x4068,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("this call needs more than {0} values at once, with the local variables around it, the most a function of Lua can hold")]
    [Help("pass some of the arguments in a table")]
    ErrTooManyValues = 0x4090,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the generated code is nested too deeply here: Lua reads about 200 blocks, brackets and operators inside of each other")]
    [Help("move a part of it into a function, or store an intermediate value in a variable")]
    ErrTooManyLevels = 0x40B0,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' is '{1}' in {2}, but '{3}' in {4}")]
    [Help("one object has to fit both, so give the member a type that does, or do not extend both")]
    ErrContradictingMember = 0x40B5,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is {1}, which only exists as a type and has no value")]
    [Help("a type is written where one is expected, such as after ':' or 'is'; use a class or a table for something that exists while the program runs")]
    ErrTypeUsedAsValue = 0x4069,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("cannot assign to {0}: an enum keeps the members it is declared with, whose values are constants")]
    [Help("use a table for values that change")]
    ErrAssignToEnum = 0x406A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot extend '{0}': it is {1}, {2}")]
    [Help("declare the members both have in common in an interface")]
    ErrExtendsNonInterface = 0x406B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is no type the compiler builds itself, so it cannot be declared with 'declare type'")]
    ErrUnknownIntrinsicType = 0x406C,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is a static field of '{1}', and assigning it here gives this one object a field of its own")]
    [Help("assign it through the class, as in '{1}.{0} = ...'")]
    WarnStaticFieldOfInstance = 0x407A,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("this is a method called 'constructor', which 'new' does not call")]
    [Help("the constructor of a class is declared without `function`: `constructor(...) ... end`")]
    WarnMethodCalledConstructor = 0x407B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("{0}")]
    [Help("move the use below the definition, or into a function that runs later")]
    ErrUsedBeforeDefinition = 0x403A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("the field '{0}' of '{1}' is never initialized, so it starts as nil although its type '{2}' does not allow nil")]
    [Help("give it a default value, assign it in every path of the constructor, or make its type nullable with '?'")]
    ErrUninitializedField = 0x403B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("an interpolated string cannot be a literal type or the name of a field")]
    [Help("write it without interpolation, such as \"user:login\"")]
    ErrInterpolatedLiteralType = 0x403C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' has no field {1}")]
    [Help("use one of its fields: {2}")]
    ErrNoSuchKey = 0x403D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'keyof' needs a struct, class or interface type, but got '{0}'")]
    ErrKeyOfNonShape = 0x403E,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("no constructor of '{0}' takes the arguments ({1})")]
    [Help("its constructors take: {2}")]
    ErrNoMatchingConstructor = 0x403F,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' cannot leave a try, catch or finally block")]
    [Help("keep the loop or label it leads to inside of the block, or move the '{0}' out of the try")]
    ErrJumpOutOfTry = 0x4040,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("a finally block cannot return")]
    [Help("return from the try or catch block instead; the finally block always runs before it")]
    ErrReturnInFinally = 0x4041,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'defer' cannot be used inside a try, catch or finally block")]
    [Help("defer before the try, or do the cleanup in a finally block")]
    ErrDeferInTry = 0x4042,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'await' inside a try block needs Lua 5.2 or newer")]
    [Help("Lua {0} cannot yield across the pcall a try block runs in; await before or after the try")]
    ErrAwaitInTryOnLua51 = 0x4043,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' needs a struct, class or interface type, but got '{1}'")]
    ErrUtilityNonShape = 0x4044,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' has no member '{1}'")]
    [Help("check the name for a typo")]
    ErrNoSuchMember = 0x4045,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("no overload of '{0}' takes the arguments ({1})")]
    [Help("its overloads take: {2}")]
    ErrNoMatchingOverload = 0x4046,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Method '{0}' shadows a method in parent class '{1}'; use 'override' to indicate this is intentional")]
    WarnMissingShadowOverride = 0x4012,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Method '{0}' on class '{1}' takes {2} parameter(s), but interface '{3}' declares {4}")]
    [Help("give the method the parameters '{3}' declares, or make the extra ones optional with '?' or a default value")]
    ErrInterfaceMethodArity = 0x4013,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Parameter '{0}' of method '{1}' on class '{2}' is '{3}', but interface '{4}' declares '{5}'")]
    [Help("a call routed through '{4}' passes a '{5}', so the parameter has to accept one")]
    ErrInterfaceMethodParamType = 0x4014,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Method '{0}' on class '{1}' returns '{2}', but interface '{3}' declares '{4}'")]
    [Help("a call routed through '{3}' expects a '{4}', so the return type has to fit into one")]
    ErrInterfaceMethodReturnType = 0x4015,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Method '{0}' on class '{1}' takes no variadic tail, but interface '{2}' declares one")]
    [Help("add a '...' parameter so arguments passed through '{2}' are not dropped")]
    ErrInterfaceMethodVararg = 0x4016,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Field '{0}' on class '{1}' is '{2}', but interface '{3}' declares '{4}'")]
    [Help("give the field the type '{3}' declares, since both reads and writes go through it")]
    ErrInterfaceFieldType = 0x4017,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Parameter '{0}' of method '{1}' on class '{2}' must declare its own default value")]
    [Help("the default interface '{3}' declares is not a literal, so it cannot be inherited into this class; write the default on this parameter")]
    ErrInterfaceDefaultNotInheritable = 0x4018,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' cannot extend '{1}': that would make it its own ancestor")]
    [Help("break the cycle so the chain of base types ends")]
    ErrCyclicInheritance = 0x4019,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Primitive type '{0}' cannot take generic type arguments")]
    ErrGenericOnPrimitive = 0x4020,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Type '{0}' expects {1} type argument(s), but got {2}")]
    ErrTypeParamArityMismatch = 0x4021,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Type argument '{0}' does not satisfy the constraint '{1}' of type parameter '{2}'")]
    [Help("use '{1}' or a type that extends or implements it")]
    ErrTypeParamBoundViolation = 0x4022,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'?' is not allowed as a type argument of '{0}' here, since a class or interface extends or implements one definite type")]
    [Help("name the type, or 'any' if it is to take every type")]
    ErrWildcardNotAllowedHere = 0x4024,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Type)]
    [Format("'{0}' has type arguments that are not known at runtime, such as type parameters; only its class is checked")]
    WarnGenericInstanceOfErased = 0x4025,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("'instanceof' requires a class or interface type, but got '{0}'")]
    [Help("test for other types with 'is {0}'")]
    ErrInstanceOfNonClass = 0x4026,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("Type '{0}' is not generic and cannot take type arguments")]
    ErrNonGenericTypeArgs = 0x4027,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Duplicate type parameter '{0}'")]
    ErrDuplicateTypeParam = 0x4028,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Instance method '{0}' on class '{1}' must be called with ':' (try `{2}:{0}(...)`); '.' would not pass the receiver as self")]
    ErrInstanceMethodNeedsColon = 0x4029,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("A function returning 'never' must not be able to complete normally")]
    [Help("end every path with a call that returns 'never' (such as `error(...)`), or with an endless loop")]
    ErrNeverFunctionCompletes = 0x402A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Type)]
    [Format("A function returning 'never' cannot return a value")]
    ErrNeverFunctionReturnsValue = 0x402B,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is called with ':' but declares no 'self' parameter; the receiver is passed as its first argument")]
    [Help("call it with '.' instead, or give it an explicit 'self' first parameter")]
    WarnColonCallWithoutSelf = 0x402C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Interface member must be declared with 'function' or 'method', found '{0}'")]
    ErrInvalidInterfaceMemberKind = 0x402D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Method '{0}' of interface '{1}' must be called with ':' (try `{2}:{0}(...)`); '.' would not pass the receiver as self")]
    [Help("members called with '.' are declared with 'function' instead")]
    ErrInterfaceMethodNeedsColon = 0x402E,

    #endregion

    #region Annotations

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation path '{0}' does not exist")]
    ErrAnnotationPathNotFound = 0x5001,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Cannot read the annotation file '{0}': {1}")]
    ErrAnnotationFileUnreadable = 0x5002,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '{0}' has invalid meta: {1}")]
    ErrAnnotationMetaInvalid = 0x5003,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '{0}' is missing an exported `apply` function")]
    ErrAnnotationMissingApply = 0x5004,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("The annotation '{0}' is defined in '{1}' and in '{2}'")]
    ErrAnnotationDuplicateName = 0x5005,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Unknown annotation '@{0}'")]
    ErrUnknownAnnotation = 0x5006,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' cannot be applied to {1}")]
    ErrAnnotationTargetMismatch = 0x5007,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' argument '{1}' must be a constant literal")]
    ErrAnnotationArgNotLiteral = 0x5008,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' is missing required argument '{1}'")]
    ErrAnnotationArgMissing = 0x5009,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' does not accept {1}")]
    ErrAnnotationArgUnknown = 0x500A,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' runtime error: {1}")]
    ErrAnnotationRuntimeError = 0x500B,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' returned malformed IR: {1}")]
    ErrAnnotationMalformedResult = 0x500C,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'@{0}' is not allowed here: an annotation file cannot use annotations itself")]
    ErrAnnotationInAnnotationFile = 0x500D,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Annotation '@{0}' argument '{1}' expects {2}, got {3}")]
    ErrAnnotationArgTypeMismatch = 0x500E,

    #endregion

    #region Sides

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Unknown side '{0}', expected one of: client, server, shared")]
    ErrUnknownSideName = 0x6001,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Symbol '{0}' is {1}-side only and cannot be used in this {2}-side file")]
    ErrSymbolWrongSide = 0x6002,

    [Level(DiagnosticLevel.Error)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Module '{0}' runs on the {1} side and cannot be imported in this {2}-side file")]
    [Help("use `import type` if only its types are needed")]
    ErrImportWrongSide = 0x6003,

    #endregion

    #region Reflection

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("Reflection is turned off, so `reflect.{0}` finds nothing")]
    [Help("set `mode` in the [reflection] section of nebra.toml to \"all\" or \"annotated\"")]
    WarnReflectionDisabled = 0x7001,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("No declaration is reflected under '{0}'")]
    [Help("reflection ids have the form `<module>::<Name>`")]
    WarnUnknownReflectionId = 0x7002,

    [Level(DiagnosticLevel.Warning)]
    [Category(DiagnosticCategory.Semantic)]
    [Format("'{0}' is not recorded for reflection: the [reflection] mode is \"annotated\" and it is not marked @reflectable")]
    [Help("mark its declaration with @reflectable")]
    WarnNotReflected = 0x7003,

    #endregion
}