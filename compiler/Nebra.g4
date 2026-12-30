// =============================================================================
// Nebra Grammar – Lua Base + Type System + Modules + Declarations
// =============================================================================
//
// Complete Lua 5.1–5.4 + LuaJIT grammar with optional type annotations,
// an import/export module system, and declare statements for .d.neb files.
//
// Type system:
//   - Primitive types via NAME (string, number, boolean, any, void, ...)
//   - Nullable:  string?  or  string | nil
//   - Unions:    string | number
//   - Arrays:    number[], string[][]
//   - Maps:      { [string]: number }
//   - Structs:   { x: number, y: string }
//   - Functions: (number, string) -> boolean
//   - Tuples:    (number, string)  (for multi-return)
//   - Grouping:  (string | number)[]
//   - Varargs:   ...: number
//   - All annotations are optional
//
// Module system:
//   - Named:      import { A, B } from "module"
//   - Default:    import A from "module"
//   - Namespace:  import * as utils from "module"
//   - Side-effect: import "module"
//   - Aliased:    import { A as B } from "module"
//   - Export:     export function / export local
//
// Declarations (.d.neb):
//   - declare function name(params): retType
//   - declare name: type
//   - declare module "name" ... end
//
// Operator precedence (low → high):
//   or → and → comparison → | → ~ → & → shift → .. → add → mul → unary → ^
//
// =============================================================================

grammar Nebra;

// =============================================================================
//  PARSER RULES
// =============================================================================

// -----------------------------------------------------------------------------
//  Program Structure
// -----------------------------------------------------------------------------

script
    : block EOF
    ;

block
    : stmt* returnStat?
    ;

// The code between the braces of an interpolated string.
interpolatedCode
    : expr EOF
    ;

// -----------------------------------------------------------------------------
//  Statements
// -----------------------------------------------------------------------------

stmt
    : ';'                                                       # EmptyStat
    | varList ASSIGN exprList                                   # AssignStat
    | functionCall                                              # FunctionCallStat
    | NEW NAME LPAREN exprList? RPAREN                          # NewStat
    | AWAIT expr                                                # AwaitStat
    | incDecStat                                                # IncDecStat_
    | label                                                     # LabelStat
    | BREAK INT?                                                 # BreakStat
    | CONTINUE                                                   # ContinueStat
    | GOTO NAME                                                 # GotoStat
    | deferStat                                                  # DeferStat_
    | guardStat                                                  # GuardStat_
    | tryStat                                                    # TryStat_
    | doBlock                                                   # DoStat
    | whileLoop                                                 # WhileStat
    | repeatLoop                                                # RepeatStat
    | ifStat                                                    # IfStat_
    | numericFor                                                # NumericForStat
    | genericFor                                                # GenericForStat
    | functionDecl                                              # FunctionDeclStat
    | localFunctionDecl                                         # LocalFunctionDeclStat
    | localDecl                                                 # LocalDeclStat
    | enumDecl                                                  # EnumDeclStat
    | importStat                                                # ImportStat_
    | exportStat                                                # ExportStat_
    | declareStat                                               # DeclareStat_
    | matchStat                                                 # MatchStat_
    | classDecl                                                 # ClassDeclStat
    | interfaceDecl                                             # InterfaceDeclStat
    | extendDecl                                                # ExtendDeclStat
    | SUPER LPAREN exprList? RPAREN                             # SuperCallStat
    ;

// --- Block Statements ---

doBlock
    : DO block END
    ;

whileLoop
    : WHILE expr DO block END
    ;

repeatLoop
    : REPEAT block UNTIL expr
    ;

// --- If / ElseIf / Else ---

ifStat
    : IF expr THEN block
      elseIfClause*
      elseClause?
      END
    ;

elseIfClause
    : ELSEIF expr THEN block
    ;

elseClause
    : ELSE block
    ;

// --- For Loops ---

numericFor
    : FOR NAME ASSIGN expr COMMA expr (COMMA expr)? DO block END
    ;

genericFor
    : FOR nameList IN exprList DO block END
    ;

// --- Labels & Goto ---

label
    : DCOLON NAME DCOLON
    ;

// --- Increment / Decrement Statements ---
// Examples:
//   x++
//   ++x
//   arr[i]~~
//   ~~obj.field

incDecStat
    : var INC                                                   # PostIncStat
    | var DEC                                                   # PostDecStat
    | INC var                                                   # PreIncStat
    | DEC var                                                   # PreDecStat
    ;

// --- Defer ---
// Defers the execution of a function call or block until the surrounding
// function returns.  Deferred calls execute in LIFO order.
//
// Examples:
//   defer file:close()
//   defer super:close()
//   defer do cleanup() end

deferStat
    : DEFER functionCall                                         # DeferCallStat
    | DEFER doBlock                                              # DeferBlockStat
    ;

// --- Guard ---
// Early exit from a function if a condition is not met.  In void functions
// the bare form `guard <cond>` returns nothing; in non-void functions the
// `else <expr>` clause provides the return value.
//
// Examples:
//   guard x > 0
//   guard x > 0 else -1
//
// An `else` on a later line behind a guard ending the branch of an `if` is the one of the `if`.

guardStat
    : GUARD expr ({ElseIsOfGuard()}? ELSE expr)?
    ;

tryStat
    : TRY block (CATCH (LPAREN NAME RPAREN)? block)? (FINALLY block)? END
    ;

// --- Return ---

returnStat
    : RETURN exprList? SEMI?
    ;

// --- Function Declarations ---

functionDecl
    : annotationList ASYNC? FUNCTION funcName funcBody
    ;

localFunctionDecl
    : annotationList LOCAL ASYNC? FUNCTION NAME funcBody
    ;

// --- Local Declaration ---
// Examples:
//   local x = 5
//   local x: number = 5
//   local a: number, b: string = 1, "hello"
//   local x <const>: number = 42

localDecl
    : annotationList LOCAL MUT? attribNameList (ASSIGN exprList)?
    ;

// -----------------------------------------------------------------------------
//  Annotations (compile-time plugins)
// -----------------------------------------------------------------------------
//
// Examples:
//   @Memoize
//   @Memoize(ttl = 60)
//   @Inject("UserService")
//   @Event(name = "onClick", once = true)

annotationList
    : annotation*
    ;

annotation
    : AT NAME (LPAREN annotationArgList? RPAREN)?
    ;

annotationArgList
    : annotationArg (COMMA annotationArg)* COMMA?
    ;

annotationArg
    : memberName ASSIGN expr                                     # NamedAnnotationArg
    | expr                                                        # PositionalAnnotationArg
    ;

// -----------------------------------------------------------------------------
//  Import Statements
// -----------------------------------------------------------------------------
//
// Examples:
//   import { Vector2, Rect } from "engine/math"
//   import { Vector2 as Vec2 } from "engine/math"
//   import Player from "entities/player"
//   import * as utils from "lib/utils"
//   import "polyfill"

importStat
    : IMPORT importModifier? importBody fromKeyword str         # ImportFrom
    | IMPORT str                                                # ImportSideEffect
    ;

importModifier
    : NAME
    ;

fromKeyword
    : NAME
    ;

importBody
    : LBRACE (importName (COMMA importName)* COMMA?)? RBRACE    # NamedImport
    | NAME                                                       # DefaultImport
    | STAR AS NAME                                               # NamespaceImport
    ;

importName
    : memberName (AS memberName)?
    ;

// -----------------------------------------------------------------------------
//  Export Statements
// -----------------------------------------------------------------------------
//
// Export wraps existing declaration forms. Semantic analysis enforces
// that exports only appear at the top level of a module.
//
// Examples:
//   export function foo(x: number): string ... end
//   export local name: string = "hello"
//   export local function bar() ... end

// --- Enum Declarations ---

enumDecl
    : annotationList ENUM NAME enumMember+ END
    ;

enumMember
    : annotationList nameAfterValue (ASSIGN expr)?
    ;

// -----------------------------------------------------------------------------
//  Classes & Interfaces
// -----------------------------------------------------------------------------

classDecl
    : annotationList ABSTRACT? classModifier? CLASS NAME typeParamList? (EXTENDS classRef)? (IMPLEMENTS classRef (COMMA classRef)*)?
      classMember*
      END
    ;

// A modifier written before `class`. Only `sealed` is one; it stays a plain name elsewhere.
classModifier
    : NAME
    ;

classMember
    : annotationList (LOCAL | PROTECTED)? STATIC? classField                               # ClassFieldMember
    | annotationList (LOCAL | PROTECTED)? STATIC? OVERRIDE? ASYNC? FUNCTION memberName funcBody # ClassMethodMember
    | annotationList PROTECTED? ABSTRACT ASYNC? FUNCTION memberName funcSignature         # ClassAbstractMethodMember
    | annotationList LOCAL? CONSTRUCTOR funcBody                                           # ClassConstructorMember
    | annotationList operatorKeyword operatorSymbol funcBody                               # ClassOperatorMember
    | annotationList OVERRIDE? NAME memberName funcBody                                    # ClassAccessorMember
    ;

// A field named like one of Nebra's keywords needs a type or a value, to tell the name from a
// modifier: `override` alone belongs to the member after it.
classField
    : nameAfterValue typeAnnotation (ASSIGN expr)?
    | nameAfterValue ASSIGN expr
    | NAME
    ;

// --- Overloadable Operators ---
// Binary arity:  +  -  *  /  //  %  ^  ..  ==  <  <=  &  |  ~  <<  >>
// Unary arity:   -  #  ~   (disambiguated from binary by parameter count)
// Index:         []  (one key)   []=  (a key and a value)
// Call:          ()  (any parameters)

operatorKeyword
    : NAME
    ;

operatorSymbol
    : PLUS                                                       # OpSymPlus
    | MINUS                                                      # OpSymMinus
    | STAR                                                       # OpSymStar
    | SLASH                                                      # OpSymSlash
    | DSLASH                                                     # OpSymDSlash
    | PERCENT                                                    # OpSymPercent
    | CARET                                                      # OpSymCaret
    | CONCAT                                                     # OpSymConcat
    | EQ                                                         # OpSymEq
    | LT                                                         # OpSymLt
    | LTE                                                        # OpSymLte
    | HASH                                                       # OpSymHash
    | AMP                                                        # OpSymAmp
    | PIPE                                                       # OpSymPipe
    | TILDE                                                      # OpSymTilde
    | LSHIFT                                                     # OpSymShl
    | GT GT                                                      # OpSymShr
    | LBRACK RBRACK ASSIGN                                       # OpSymNewIndex
    | LBRACK RBRACK                                              # OpSymIndex
    | LPAREN RPAREN                                              # OpSymCall
    ;

interfaceDecl
    : annotationList interfaceKeyword NAME typeParamList? (EXTENDS classRef (COMMA classRef)*)?
      interfaceMember*
      END
    ;

// `contract` is a strict interface. It stays a plain name everywhere else.
interfaceKeyword
    : INTERFACE
    | {TokenStream.LT(1).Text == "contract"}? NAME
    ;

// --- Generic Type Parameters (on class/interface/function decls) ---
// Examples:
//   <T>
//   <T extends Comparable<T>>
//   <K, V>
//   <T extends Base implements IShow, IClone>

typeParamList
    : LT typeParam (COMMA typeParam)* GT
    ;

typeParam
    : NAME (EXTENDS typeExpr)? (IMPLEMENTS typeExpr (COMMA typeExpr)*)?
    ;

// --- Reference to a (possibly generic) class or interface in extends/implements ---
// Examples:
//   Foo
//   Pair<K, V>

classRef
    : NAME typeArgList?
    ;

interfaceMember
    : annotationList fieldName typeAnnotation                            # InterfaceFieldMember
    | annotationList ASYNC? interfaceMemberKind memberName funcBody      # InterfaceDefaultMethodMember
    | annotationList ASYNC? interfaceMemberKind memberName funcSignature # InterfaceMethodMember
    ;

// A member of an interface in a declaration file: fields and method signatures, never a body.
// Kept apart from interfaceMember, where a signature followed by another method is ambiguous with
// a default method whose body opens with a function statement; telling them apart there needs
// lookahead to the end of the interface, which is quadratic in its size.
declareInterfaceMember
    : annotationList fieldName typeAnnotation                            # DeclareInterfaceFieldMember
    | annotationList ASYNC? interfaceMemberKind memberName funcSignature # DeclareInterfaceMethodMember
    ;

interfaceMemberKind
    : FUNCTION
    | NAME
    ;

// --- Extension Blocks ---
// Adds methods, getters and operators to an existing type (class, interface or built-in like
// string/number). Every use lowers at compile time to a plain function call, so it works on any type.

extendDecl
    : annotationList EXTEND typeExpr extendMethod* END
    ;

extendMethod
    : annotationList ASYNC? FUNCTION memberName funcBody                             # ExtendFunctionMember
    | annotationList NAME memberName funcBody                                        # ExtendGetterMember
    | annotationList operatorKeyword operatorSymbol funcBody                         # ExtendOperatorMember
    ;

exportStat
    : annotationList EXPORT functionDecl                         # ExportFunction
    | annotationList EXPORT localFunctionDecl                    # ExportLocalFunction
    | annotationList EXPORT localDecl                            # ExportLocal
    | annotationList EXPORT enumDecl                             # ExportEnum
    | annotationList EXPORT classDecl                            # ExportClass
    | annotationList EXPORT interfaceDecl                        # ExportInterface
    | annotationList EXPORT extendDecl                           # ExportExtend
    | annotationList EXPORT declareStat                          # ExportDeclare
    | exportFromStat                                             # ExportFrom
    ;

exportFromStat
    : EXPORT LBRACE (importName (COMMA importName)* COMMA?)? RBRACE fromKeyword str
    ;

// -----------------------------------------------------------------------------
//  Match / Pattern Matching
// -----------------------------------------------------------------------------

matchStat
    : MATCH expr matchArm+ END
    ;

matchExpr
    : MATCH expr matchExprArm+ END
    ;

matchArm
    : CASE matchPattern (WHEN expr)? THEN block
    ;

matchExprArm
    : CASE matchPattern (WHEN expr)? THEN expr
    ;

matchPattern
    : NAME typeAnnotation                                        # BindingPattern
    | expr                                                       # ValuePattern
    ;

// -----------------------------------------------------------------------------
//  Declare Statements (.d.neb type definition files)
// -----------------------------------------------------------------------------
//
// Type-only declarations for existing Lua code / libraries.
// No bodies, no values – just signatures and types.
//
// Examples:
//   declare function print(msg: string): void
//   declare function type(v: any): string
//   declare tostring: (any) -> string
//   declare math: { abs: (number) -> number, pi: number }
//   declare type Partial<T>
//
//   declare module "socket"
//       function tcp(): Socket
//       function udp(): Socket
//       gettime: () -> number
//   end

declareStat
    : annotationList DECLARE declareBody
    ;

declareBody
    : ASYNC? FUNCTION funcName funcSignature                     # DeclareFunction
    | NAME typeAnnotation                                        # DeclareVariable
    | MODULE str declareModuleBlock END                           # DeclareModule
    | ENUM NAME declareEnumMember+ END                           # DeclareEnum
    | EXTEND typeExpr declareExtendMethod* END                   # DeclareExtend
    | ABSTRACT? classModifier? CLASS NAME typeParamList? (EXTENDS classRef)? (IMPLEMENTS classRef (COMMA classRef)*)?
      declareClassMember*
      END                                                        # DeclareClass
    | interfaceKeyword NAME typeParamList? (EXTENDS classRef (COMMA classRef)*)?
      declareInterfaceMember*
      END                                                        # DeclareInterface
    | NAME NAME typeParamList                                    # DeclareIntrinsicType
    ;

declareClassMember
    : annotationList (LOCAL | PROTECTED)? STATIC? declareFieldName                                  # DeclareClassFieldMember
    | annotationList (LOCAL | PROTECTED)? STATIC? OVERRIDE? ABSTRACT? ASYNC? FUNCTION memberName funcSignature  # DeclareClassMethodMember
    | annotationList LOCAL? CONSTRUCTOR funcSignature                                                # DeclareClassConstructorMember
    | annotationList operatorKeyword operatorSymbol funcSignature                                    # DeclareClassOperatorMember
    | annotationList OVERRIDE? NAME memberName funcSignature                                         # DeclareClassAccessorMember
    ;

// A field of a declared class. Existing Lua may name one like a Nebra keyword, which needs its
// type to tell it from a modifier: `override` alone belongs to the member after it.
declareFieldName
    : memberName typeAnnotation
    | NAME
    ;

// Function signature: params + optional return type. No body.
// Used in declare and inside declare module blocks.
// Examples:
//   (x: number, y: number): Vector2
//   (msg: string, ...: any): void
//   ()

funcSignature
    : typeParamList? LPAREN signatureParamList? RPAREN funcReturn?
    ;

// The parameters of a signature. Without a body their names only document them, so any of
// Nebra's keywords will do.
signatureParamList
    : signatureParam (COMMA signatureParam)* (COMMA varargParam)?
    | varargParam
    ;

signatureParam
    : annotationList memberName typeAnnotation? (ASSIGN expr)?
    ;

// A function's return: either a plain type or a type predicate `param is Type`
// (a boolean at runtime that narrows `param` to `Type` where the call is used as a guard).
funcReturn
    : COLON NAME IS typeExpr                                    # PredicateReturn
    | COLON typeExpr                                            # PlainReturn
    ;

// --- Declare Module Block ---
// Contains function signatures, typed variable declarations and the types that go with them.
// No executable code, no values. Types of other modules are imported, and names of other modules
// passed on with `export { ... } from`. A `local` type is used by the module without being exported.
//
// Examples:
//   declare module "math"
//       function abs(x: number): number
//       function sqrt(x: number): number
//       pi: number
//       huge: number
//       maxinteger: number
//   end

declareModuleBlock
    : declareModuleMember*
    ;

declareEnumMember
    : annotationList memberName typeAnnotation? (ASSIGN constant)?
    ;

// The value a declared member has at runtime. It is known without running anything, so this is what
// is left of `expr`, with the same precedence. A whole expression could go on with a keyword such
// as `is`, which may as well be the name of the next member. A name is read to say that it is none.
constant
    : number                                                    # NumberConstant
    | str                                                       # StringConstant
    | NAME suffix*                                              # NameConstant
    | LPAREN constant RPAREN                                    # ParenConstant
    | <assoc=right> constant CARET constant                     # PowerConstant
    | unaryOp constant                                          # UnaryConstant
    | constant multiplicativeOp constant                        # MultiplicativeConstant
    | constant additiveOp constant                              # AdditiveConstant
    | <assoc=right> constant CONCAT constant                    # ConcatConstant
    | constant shiftOp constant                                 # BitShiftConstant
    | constant AMP constant                                     # BitwiseAndConstant
    | constant TILDE constant                                   # BitwiseXorConstant
    | constant PIPE constant                                    # BitwiseOrConstant
    ;

declareModuleMember
    : annotationList ASYNC? FUNCTION declareFuncName funcSignature # ModuleDeclareFunction
    | annotationList memberName typeAnnotation                   # ModuleDeclareVariable
    | annotationList LOCAL? ENUM NAME declareEnumMember+ END     # ModuleDeclareEnum
    | annotationList LOCAL? ABSTRACT? classModifier? CLASS NAME typeParamList? (EXTENDS classRef)? (IMPLEMENTS classRef (COMMA classRef)*)?
      declareClassMember*
      END                                                        # ModuleDeclareClass
    | annotationList LOCAL? interfaceKeyword NAME typeParamList? (EXTENDS classRef (COMMA classRef)*)?
      declareInterfaceMember*
      END                                                        # ModuleDeclareInterface
    | annotationList EXTEND typeExpr declareExtendMethod* END     # ModuleDeclareExtend
    | importStat                                                 # ModuleDeclareImport
    | exportFromStat                                             # ModuleDeclareExportFrom
    ;

declareFuncName
    : memberName (DOT memberName)* (COLON memberName)?
    ;

// An extension block in a declaration file: signatures without bodies.
declareExtendMethod
    : annotationList ASYNC? FUNCTION memberName funcSignature                        # DeclareExtendFunctionMember
    | annotationList NAME memberName funcSignature                                   # DeclareExtendGetterMember
    | annotationList operatorKeyword operatorSymbol funcSignature                    # DeclareExtendOperatorMember
    ;

// -----------------------------------------------------------------------------
//  Function Components
// -----------------------------------------------------------------------------

funcName
    : NAME (DOT memberName)* (COLON memberName)?
    ;

// Function body with optional return type after closing paren.
// Examples:
//   function foo(x: number): string ... end
//   function bar(a, b) ... end
//   function baz(): (number, string) ... end   -- multi-return

funcBody
    : typeParamList? LPAREN paramList? RPAREN funcReturn? block END
    ;

// --- Parameter List ---
// Supports optional type annotations on each param and on varargs.
// Examples:
//   (x: number, y: string)
//   (name, value)
//   (fmt: string, ...: any)
//   (...)

paramList
    : param (COMMA param)* (COMMA varargParam)?                 # ParamListWithNames
    | varargParam                                               # ParamListVararg
    ;

param
    : annotationList NAME typeAnnotation? (ASSIGN expr)?
    ;

varargParam
    : ELLIPSIS NAME? typeAnnotation?
    ;

// --- Name / Variable Lists ---

varList
    : var (COMMA var)*
    ;

nameList
    : NAME (COMMA NAME)*
    ;

// --- Lua 5.4 Attributes with optional type ---
// Examples:
//   x
//   x: number
//   x <const>
//   x <const>: number

attribNameList
    : attribName (COMMA attribName)*
    ;

attribName
    : NAME attrib? typeAnnotation?
    ;

attrib
    : LT NAME GT
    ;

// --- Expression Lists ---

exprList
    : expr (COMMA expr)*
    ;


// -----------------------------------------------------------------------------
//  Type Annotations
// -----------------------------------------------------------------------------

typeAnnotation
    : COLON typeExpr
    ;


// -----------------------------------------------------------------------------
//  Type Expressions
// -----------------------------------------------------------------------------
//
// Precedence (low → high):
//   union |  →  suffixes [] ?  →  atoms
//
// Examples showing the full range:
//
//   number                              named type (primitive or custom)
//   nil                                 nil type
//   string?                             nullable   (sugar for string | nil)
//   string | number                     union
//   string | nil                         union with nil
//   number[]                            array of numbers
//   number[][]                          nested array
//   number[]?                           nullable array
//   string?[]                           array of nullable strings
//   string?[]?                          nullable array of nullable strings
//   (string | number)[]                 array of union (via grouping)
//   { x: number, y: number }            struct type
//   { [string]: number }                map type
//   (number, string) -> boolean         function type
//   () -> void                          no-param function
//   (number) -> (string, boolean)       function with multi-return
//   (string, number)                    tuple (used for multi-return)
//   "user:login" | 1 | true             literal types
//   keyof Events                        the field names of Events as literal types
//   Events[K]                           the type of the field K of Events

typeExpr
    : typeSingle (PIPE typeSingle)*                             # UnionType
    ;

// Single type with zero or more postfix suffixes.
// Suffixes are applied left-to-right, so:
//   string?[]   = (string?) followed by [] = array of nullable string
//   number[]?   = (number[]) followed by ? = nullable array of number

typeSingle
    : typeAtom typeSuffix*                                      # PostfixType
    ;

typeSuffix
    : LBRACK RBRACK                                             # ArraySuffix
    | QMARK                                                     # NullableSuffix
    | LBRACK typeExpr RBRACK                                    # IndexedAccessSuffix
    ;

// --- Atomic Types ---

typeAtom
    : NIL                                                       # NilType
    | FUNCTION                                                  # BareFunctionType
    | KEYOF typeSingle                                          # KeyOfType
    | str                                                       # StringLiteralType
    | MINUS? number                                             # NumberLiteralType
    | TRUE                                                      # TrueLiteralType
    | FALSE                                                     # FalseLiteralType
    | NAME typeArgList?                                         # NamedType
    | functionType                                              # FuncType
    | tableType                                                 # TableType_
    | LPAREN typeExpr (COMMA typeExpr)* RPAREN                  # GroupedOrTupleType
    | ELLIPSIS typeSingle                                       # VariadicType
    ;

// --- Generic Type Arguments ---
// Used when referencing a generic type.
// Examples:
//   List<number>
//   Map<string, Foo>
//   List<? extends Animal>
//   Consumer<? super Dog>
//   Box<?>

typeArgList
    : LT typeArg (COMMA typeArg)* GT
    ;

typeArg
    : typeExpr                                                  # ConcreteTypeArg
    | QMARK (EXTENDS typeExpr | SUPER typeExpr)?                # WildcardTypeArg
    ;

// --- Function Types ---
// The param list contains types, each optionally named. A name documents the parameter and has
// no effect on which functions fit.
// Return type is a full typeExpr, so multi-return uses tuple grouping.
// Examples:
//   () -> void
//   (number) -> string
//   (number, string) -> boolean
//   (entity: number, value: string?) -> nil
//   () -> (number, string)             -- returns tuple

functionType
    : LPAREN functionTypeParams? RPAREN ARROW typeExpr
    ;

functionTypeParams
    : functionTypeParam (COMMA functionTypeParam)*
    ;

functionTypeParam
    : (memberName COLON)? typeExpr
    ;

// --- Table Types ---
// Three distinct forms, disambiguated by first tokens after '{':
//   RBRACE           → empty table
//   LBRACK           → map type     { [K]: V }
//   NAME COLON       → struct type  { field: T, ... }

tableType
    : LBRACE RBRACE                                             # EmptyTableType
    | LBRACE LBRACK typeExpr RBRACK COLON typeExpr RBRACE       # MapType
    | LBRACE structField (COMMA structField)* COMMA? RBRACE     # StructType
    ;

structField
    : metaModifier? fieldName COLON typeExpr
    ;

// Only a modifier in front of the name of a field, so Lua code keeps its variables called `meta`.
metaModifier
    : {TokenStream.LT(1).Text == "meta"}? NAME
    ;

fieldName
    : memberName
    | str
    ;


// -----------------------------------------------------------------------------
//  Expressions
// -----------------------------------------------------------------------------
//
// Precedence by alternative order (ANTLR4: earlier alternative = higher precedence / tighter binding).

expr
    : NIL                                                       # NilLiteral
    | TRUE                                                      # TrueLiteral
    | FALSE                                                     # FalseLiteral
    | number                                                    # NumberLiteral
    | LUAJIT_NUMBER                                             # LuaJitNumberLiteral
    | str                                                       # StringLiteral
    | ELLIPSIS                                                  # VarargExpr
    | functionDef                                               # FunctionDefExpr
    | prefixExp                                                 # PrefixExpr
    | tableConstructor                                          # TableConstructorExpr
    | matchExpr                                                 # MatchExprExpr
    | SUPER LPAREN exprList? RPAREN                             # SuperCallExpr

    // --- Power (tightest, right-associative) ---

    | <assoc=right> expr CARET expr                             # PowerExpr

    // --- Unary prefix ---

    | unaryOp expr                                              # UnaryExpr
    | BANG expr                                                 # AltLogicalNotExpr
    | AWAIT expr                                                # AwaitExpr
    | TYPEOF expr                                               # TypeOfExpr
    | INC expr                                                  # PreIncExpr
    | DEC expr                                                  # PreDecExpr

    // --- Postfix ---

    | expr BANG                                                 # NonNilAssertExpr
    | expr {IsOnSameLine()}? INC                                # PostIncExpr
    | expr {IsOnSameLine()}? DEC                                # PostDecExpr

    // --- Binary Operators (high → low precedence) ---

    | expr multiplicativeOp expr                                # MultiplicativeExpr
    | expr additiveOp expr                                      # AdditiveExpr
    | <assoc=right> expr CONCAT expr                            # ConcatExpr
    | expr shiftOp expr                                         # BitShiftExpr
    | expr AMP expr                                             # BitwiseAndExpr
    | expr TILDE expr                                           # BitwiseXorExpr
    | expr PIPE expr                                            # BitwiseOrExpr

    // --- Type check / cast (tighter than comparison, looser than bit ops) ---

    | expr IS typeExpr                                          # TypeCheckExpr
    | expr AS typeExpr                                          # TypeCastExpr
    | expr INSTANCEOF typeAtom                                  # InstanceOfExpr

    | expr compareOp expr                                       # ComparisonExpr
    | expr AND expr                                             # LogicalAndExpr
    | expr ANDAND expr                                          # AltLogicalAndExpr
    | <assoc=right> expr QQ expr                                # NilCoalesceExpr
    | expr OR expr                                              # LogicalOrExpr
    | expr OROR expr                                            # AltLogicalOrExpr
    ;

// --- Operator Groups ---

compareOp
    : LT                                                        # LtOp
    | GT                                                        # GtOp
    | LTE                                                       # LteOp
    | GTE                                                       # GteOp
    | NEQ                                                       # NeqOp
    | BANGEQ                                                    # AltNeqOp
    | EQ                                                        # EqOp
    ;

shiftOp
    : LSHIFT                                                    # LshiftOp
    | GT GT                                                     # RshiftOp
    ;

additiveOp
    : PLUS                                                      # AddOp
    | MINUS                                                     # SubOp
    ;

multiplicativeOp
    : STAR                                                      # MulOp
    | SLASH                                                     # DivOp
    | DSLASH                                                    # FloorDivOp
    | PERCENT                                                   # ModOp
    ;

unaryOp
    : NOT                                                       # LogicalNotOp
    | HASH                                                      # LengthOp
    | MINUS                                                     # NegateOp
    | TILDE                                                     # BitwiseNotOp
    ;

// -----------------------------------------------------------------------------
//  Prefix Expressions
// -----------------------------------------------------------------------------

// A number is no function. What stands behind one has to reach a member of it first, so a line that
// starts with a parenthesis below `local x = 1` is a statement of its own, as in Lua.

prefixExp
    : varOrExp suffix*
    | number (access | methodCall) suffix*
    ;

varOrExp
    : NAME                                                      # NameVarOrExp
    | LPAREN expr RPAREN                                        # ParenVarOrExp
    | NEW NAME LPAREN exprList? RPAREN                          # NewVarOrExp
    | SUPER COLON memberName args                               # SuperMethodVarOrExp
    ;

suffix
    : access
    | invocation
    ;

access
    : DOT memberName                                            # DotSuffix
    | QDOT memberName                                           # OptDotSuffix
    | LBRACK expr RBRACK                                        # IndexSuffix
    | BANG                                                      # NonNilSuffix
    ;

invocation
    : methodCall                                                # MethodCallSuffix
    | args                                                      # CallSuffix
    | QMARK args                                                # OptCallSuffix
    ;

methodCall
    : COLON memberName args
    ;

// A name after '.' or ':' and the key of a table field. Lua has none of Nebra's own keywords,
// so a library may well use one of them as a member name, such as string.match or ffi.new.
memberName
    : NAME
    | AS | DECLARE | ENUM | EXPORT | IMPORT | IS | CASE | MATCH | MODULE | MUT | WHEN
    | ASYNC | AWAIT | ABSTRACT | CLASS | INTERFACE | EXTENDS | EXTEND | IMPLEMENTS | CONSTRUCTOR
    | STATIC | NEW | SUPER | OVERRIDE | PROTECTED | TYPEOF | INSTANCEOF | KEYOF | DEFER | GUARD
    | TRY | CATCH | FINALLY
    | CONTINUE
    ;

// A member name that follows the value of another member without anything in between, as in a class
// or an enum. `as`, `is` and `instanceof` would continue that value.
nameAfterValue
    : NAME
    | DECLARE | ENUM | EXPORT | IMPORT | CASE | MATCH | MODULE | MUT | WHEN
    | ASYNC | AWAIT | ABSTRACT | CLASS | INTERFACE | EXTENDS | EXTEND | IMPLEMENTS | CONSTRUCTOR
    | STATIC | NEW | SUPER | OVERRIDE | PROTECTED | TYPEOF | KEYOF | DEFER | GUARD
    | TRY | CATCH | FINALLY
    | CONTINUE
    ;

// --- Variables (assignment targets) ---

var
    : NAME                                                      # NameVar
    | varOrExp suffix* DOT memberName                           # FieldVar
    | varOrExp suffix* LBRACK expr RBRACK                       # IndexVar
    ;

// --- Function Calls ---

// A call used as a statement ends with an invocation and takes every one that follows, as in Lua:
// `f(1)(2):m(3)` is one statement, also with a line break in front of a parenthesis.

functionCall
    : varOrExp (access* invocation)+                            # CallChain
    | number (access+ invocation | methodCall) (access* invocation)*   # NumberCallChain
    | SUPER COLON memberName args                               # SuperMethodCall
    ;

// --- Call Arguments ---

args
    : LPAREN exprList? RPAREN                                   # ParenArgs
    | tableConstructor                                          # TableArgs
    | str                                                       # StringArgs
    ;

// -----------------------------------------------------------------------------
//  Function Definitions (anonymous)
// -----------------------------------------------------------------------------

functionDef
    : ASYNC? FUNCTION funcBody
    ;

// -----------------------------------------------------------------------------
//  Table Constructors
// -----------------------------------------------------------------------------
//
// A named-function field is shorthand for the `Name = function ... end` form:
//
//   { function foo(x: number): number return x end }
//   { foo = function(x: number): number return x end }   -- identical
//
// The key is the plain identifier, so it produces a string key exactly like
// `Name = exp`. `function` followed by `(` is still the anonymous-function
// expression; the following NAME is what selects this alternative. There is no
// `function t:method()` form inside a table — write the `self` parameter out.

tableConstructor
    : LBRACE fieldList? RBRACE
    ;

fieldList
    : field (fieldSep field)* fieldSep?
    ;

field
    : LBRACK expr RBRACK ASSIGN expr                            # BracketField
    | memberName ASSIGN expr                                    # NameField
    | ASYNC? FUNCTION memberName funcBody                       # FunctionField
    | expr                                                      # ValueField
    ;

fieldSep
    : COMMA
    | SEMI
    ;

// -----------------------------------------------------------------------------
//  Literal Helpers
// -----------------------------------------------------------------------------

number
    : INT                                                       # IntLit
    | HEX                                                       # HexLit
    | FLOAT                                                     # FloatLit
    | HEX_FLOAT                                                 # HexFloatLit
    | MALFORMED_NUMBER                                          # MalformedLit
    ;

str
    : NORMAL_STRING                                             # DoubleQuotedStr
    | CHAR_STRING                                               # SingleQuotedStr
    | LONG_STRING                                               # LongStr
    | INTERP_STRING                                             # InterpolatedStr
    ;


// =============================================================================
//  LEXER RULES
// =============================================================================

// -----------------------------------------------------------------------------
//  Keywords
// -----------------------------------------------------------------------------

AND      : 'and';
BREAK    : 'break';
DO       : 'do';
ELSE     : 'else';
ELSEIF   : 'elseif';
END      : 'end';
FALSE    : 'false';
FOR      : 'for';
FUNCTION : 'function';
GOTO     : 'goto';
IF       : 'if';
IN       : 'in';
LOCAL    : 'local';
NIL      : 'nil';
NOT      : 'not';
OR       : 'or';
REPEAT   : 'repeat';
RETURN   : 'return';
THEN     : 'then';
TRUE     : 'true';
UNTIL    : 'until';
WHILE    : 'while';

// --- Nebra Keywords ---

AS       : 'as';
DECLARE  : 'declare';
ENUM     : 'enum';
EXPORT   : 'export';
IMPORT   : 'import';
IS       : 'is';
CASE     : 'case';
MATCH    : 'match';
MODULE   : 'module';
MUT      : 'mut';
WHEN     : 'when';
ASYNC       : 'async';
AWAIT       : 'await';
ABSTRACT    : 'abstract';
CLASS       : 'class';
INTERFACE   : 'interface';
EXTENDS     : 'extends';
EXTEND      : 'extend';
IMPLEMENTS  : 'implements';
CONSTRUCTOR : 'constructor';
STATIC      : 'static';
NEW         : 'new';
SUPER       : 'super';
OVERRIDE    : 'override';
PROTECTED   : 'protected';
TYPEOF      : 'typeof';
KEYOF       : 'keyof';
INSTANCEOF  : 'instanceof';
DEFER       : 'defer';
GUARD       : 'guard';
TRY         : 'try';
CATCH       : 'catch';
FINALLY     : 'finally';
CONTINUE    : 'continue';

// -----------------------------------------------------------------------------
//  Operators & Punctuation
// -----------------------------------------------------------------------------

// Multi-character (longest match first)

ELLIPSIS : '...';
CONCAT   : '..';
DCOLON   : '::';
ARROW    : '->';
LSHIFT   : '<<';
DSLASH   : '//';
EQ       : '==';
NEQ      : '~=';
LTE      : '<=';
GTE      : '>=';
QQ       : '??';
QDOT     : '?.';
INC      : '++';
DEC      : '~~';
ANDAND   : '&&';
OROR     : '||';
BANGEQ   : '!=';

// Single-character

PLUS     : '+';
MINUS    : '-';
STAR     : '*';
SLASH    : '/';
PERCENT  : '%';
CARET    : '^';
HASH     : '#';
AMP      : '&';
TILDE    : '~';
PIPE     : '|';
LT       : '<';
GT       : '>';
ASSIGN   : '=';
QMARK    : '?';
BANG     : '!';
AT       : '@';

// Delimiters

LPAREN   : '(';
RPAREN   : ')';
LBRACE   : '{';
RBRACE   : '}';
LBRACK   : '[';
RBRACK   : ']';
SEMI     : ';';
COLON    : ':';
COMMA    : ',';
DOT      : '.';

// -----------------------------------------------------------------------------
//  String Literals
// -----------------------------------------------------------------------------

// What a string or comment contains decides where it ends: the closing bracket has to have as many
// '=' as the opening one, and the code of an interpolated string has strings of its own. The rules
// match the opening, the methods in Syntax/NebraLexer.cs read the rest.

NORMAL_STRING
    : ["] { ReadString('"'); }
    ;

CHAR_STRING
    : ['] { ReadString('\''); }
    ;

LONG_STRING
    : '[' '='* '[' { ReadLongString(); }
    ;

INTERP_STRING
    : [`] { ReadInterpolatedString(); }
    ;

// -----------------------------------------------------------------------------
//  Numeric Literals
// -----------------------------------------------------------------------------

INT
    : Digit+
    ;

HEX
    : '0' [xX] HexDigit+
    ;

FLOAT
    : Digit+ '.' Digit+ ExponentPart?
    | Digit+ '.' ExponentPart
    | Digit+ '.' { IsNumberDot() }?
    | '.' Digit+ ExponentPart?
    | Digit+ ExponentPart
    ;

HEX_FLOAT
    : '0' [xX] HexDigit+ '.' HexDigit* HexExponentPart?
    | '0' [xX] '.' HexDigit+ HexExponentPart?
    | '0' [xX] HexDigit+ HexExponentPart
    ;

// The 64-bit integers and imaginary numbers of LuaJIT, such as `1LL`, `0x10ULL` and `2.5i`.
LUAJIT_NUMBER
    : (Digit+ | '0' [xX] HexDigit+) [uU]? [lL] [lL]
    | (INT | HEX | Digit+ '.' Digit+ ExponentPart? | Digit+ ExponentPart | HEX_FLOAT) [iI]
    ;

// Digits that run into letters, such as `0x`, `1e` or `12px`. The rules above win where they read
// as much.
MALFORMED_NUMBER
    : Digit+ ('.' Digit+)? [a-zA-Z_] [a-zA-Z_0-9]*
    ;

// -----------------------------------------------------------------------------
//  Identifiers
// -----------------------------------------------------------------------------

NAME
    : [a-zA-Z_] [a-zA-Z_0-9]*
    ;

// -----------------------------------------------------------------------------
//  Comments & Whitespace
// -----------------------------------------------------------------------------

LONG_COMMENT
    : '--[' '='* '[' { ReadLongComment(); } -> channel(HIDDEN)
    ;

LINE_COMMENT
    : [-] [-] { ReadLineComment(); } -> channel(HIDDEN)
    ;

WS
    : [ \t\r\n\u000B\u000C]+ -> skip
    ;

SHEBANG
    : '#!' ~[\r\n]* -> channel(HIDDEN)
    ;

// -----------------------------------------------------------------------------
//  Lexer Fragments
// -----------------------------------------------------------------------------

fragment Digit
    : [0-9]
    ;

fragment HexDigit
    : [0-9a-fA-F]
    ;

fragment ExponentPart
    : [eE] [+-]? Digit+
    ;

fragment HexExponentPart
    : [pP] [+-]? Digit+
    ;
