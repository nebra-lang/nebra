using Antlr4.Runtime;
using Nebra.IR;
using Nebra.LPS.Tests.Harness;
using Newtonsoft.Json.Linq;

namespace Nebra.LPS.Tests.Features;

/// <summary>The grammar VS Code colours a file with, compared with the lexer the compiler reads it with.</summary>
public sealed class TextMateGrammarTests
{
    private static readonly JObject Source = JObject.Parse(ExtensionFiles.Read("syntaxes/nebra.tmLanguage.json"));

    private static readonly string[] KeywordScopes = ["keyword", "storage", "constant.language", "variable.language"];
    private static readonly string[] OperatorScopes = ["keyword.operator", "punctuation.definition"];

    [Theory]
    [InlineData("local a = `a \\{ b`\nlocal b = 1", "\\{", "constant.character.escape")]
    [InlineData("local a = `a \\{ b`\nlocal b = 1", "local", "storage.modifier")]
    [InlineData("print(`{f({ a = 1 })} text`)", " text", "string.interpolated")]
    [InlineData("local s = \"abc\nlocal t = 1", "t", null)]
    [InlineData("local s = \"\nlocal t = 1", "t", null)]
    [InlineData("local s = 'a\\\nb' .. t", "b", "string.quoted.single")]
    [InlineData("local s = 'a\\\nb' .. t", "..", "keyword.operator.concat")]
    [InlineData("local s = \"\\x41\\u{48}\"", "\\u{48}", "constant.character.escape")]
    [InlineData("a == b", "==", "keyword.operator.comparison")]
    [InlineData("a ~= b", "~=", "keyword.operator.comparison")]
    [InlineData("x = 5", "=", "keyword.operator.assignment")]
    [InlineData("obj:method(1)", "method", "entity.name.function.method")]
    [InlineData("obj:method \"text\"", "method", "entity.name.function.method")]
    [InlineData("string.match(text, \"a\")", "match", "entity.name.function.method")]
    [InlineData("object?.new(1)", "new", "entity.name.function.method")]
    [InlineData("local t = { match = 5 }", "match", "variable.other.property")]
    [InlineData("local x: Shape = y", "Shape", "entity.name.type")]
    [InlineData("local x: string = y", "string", "support.type.primitive")]
    [InlineData("local f: (number) -> string = y", "string", "support.type.primitive")]
    [InlineData("function f(x: any): x is Shape", "Shape", "entity.name.type")]
    [InlineData("a & b", "&", "keyword.operator.bitwise")]
    [InlineData("a | b", "|", "keyword.operator.bitwise")]
    [InlineData("a ~ b", "~", "keyword.operator.bitwise")]
    [InlineData("a << b", "<<", "keyword.operator.bitwise")]
    [InlineData("a >> b", ">>", "keyword.operator.bitwise")]
    [InlineData("a // b", "//", "keyword.operator.arithmetic")]
    [InlineData("a ?? b", "??", "keyword.operator.nullcoalescing")]
    [InlineData("x~~", "~~", "keyword.operator.increment")]
    [InlineData("name!.length", "!", "keyword.operator.nonnull")]
    [InlineData("!name", "!", "keyword.operator.logical")]
    [InlineData("local x: Box<Box<Shape>> = y", ">", "punctuation.definition.typeparameters.end")]
    [InlineData("a < b", "<", "keyword.operator.comparison")]
    [InlineData("x = .5", ".5", "constant.numeric.float")]
    [InlineData("x = 1e5", "1e5", "constant.numeric.float")]
    [InlineData("x = 0x.8p1", "0x.8p1", "constant.numeric.hex")]
    [InlineData("x = 1..5", "..", "keyword.operator.concat")]
    [InlineData("x = 1LL + 0x10ULL", "1LL", "constant.numeric.integer")]
    [InlineData("x = 1LL + 0x10ULL", "0x10ULL", "constant.numeric.hex")]
    [InlineData("x = 2.5i", "2.5i", "constant.numeric.float")]
    [InlineData("    static match = 1", "match", "variable.other.property")]
    [InlineData("    match = 1", "match", "variable.other.property")]
    [InlineData("import { match as other } from \"a\"", "other", null)]
    [InlineData("x = 5. + y", "5.", "constant.numeric.float")]
    [InlineData("x = 5.e3", "5.e3", "constant.numeric.float")]
    [InlineData("x = 5.hour", "hour", "variable.other.property")]
    [InlineData("local s = \"a\\z\n\n   b\" .. t", "   b", "string.quoted.double")]
    [InlineData("local s = \"a\\z\n\n   b\" .. t", "..", "keyword.operator.concat")]
    [InlineData("local s = \"a\\z  b\" .. t", "..", "keyword.operator.concat")]
    [InlineData("print(`\\x41 \\u{48}`)", "\\u{48}", "constant.character.escape")]
    [InlineData("print(`\\065`)", "\\065", "constant.character.escape")]
    [InlineData("print(`{f(\"}\")} text`)", " text", "string.interpolated")]
    [InlineData("local s = [==[a]]b]=]c]==] .. t", "a]]b]=]c", "string.quoted.other.long")]
    [InlineData("local s = [==[a]]b]=]c]==] .. t", "..", "keyword.operator.concat")]
    [InlineData("--[==[a]]b]==] local x = 1", "local", "storage.modifier")]
    [InlineData("declare module \"m\"\n    local class Hidden end\nend", "local", "storage.modifier")]
    [InlineData("declare module \"m\"\n    local class Hidden end\nend", "Hidden", "entity.name.type.class")]
    [InlineData("declare extend string", "string", "support.type.primitive")]
    [InlineData("export declare enum Color", "Color", "entity.name.type.class")]
    [InlineData("    match: string", "match", "variable.other.property")]
    [InlineData("function f(end_, match: string)", "match", "variable.other.property")]
    [InlineData("local const = 1", "const", null)]
    [InlineData("local x <const> = 1", "const", "storage.modifier")]
    [InlineData("local sealed = 1", "sealed", null)]
    [InlineData("sealed class A", "sealed", "storage.modifier")]
    [InlineData("get name(): string", "get", "storage.type")]
    [InlineData("set name(value: string)", "set", "storage.type")]
    [InlineData("local get = 1", "get", null)]
    [InlineData("operator []=(key: string, value: number)", "[]=", "keyword.operator")]
    [InlineData("interface contract", "contract", "entity.name.type")]
    [InlineData("contract Named", "contract", "storage.type")]
    [InlineData("function match(text: string)", "match", "entity.name.function")]
    [InlineData("import type { A } from \"a\"", "type", "keyword.control.import")]
    [InlineData("goto done", "done", "entity.name.label")]
    [InlineData("#!/usr/bin/env nebra", "#!/usr/bin/env nebra", "comment.line")]
    [InlineData("--- @returns number the size", "@returns", "storage.type.class.luadoc")]
    [InlineData("---[[ a line\nlocal x = 1", "local", "storage.modifier")]
    public void ColoursATextAsWhatItIs(string source, string text, string? scope)
    {
        var tokens = Tokenize(source);
        var token = tokens.FirstOrDefault(token => token.Text.Trim() == text.Trim());

        if (scope == null) Assert.DoesNotContain(tokens, candidate => candidate.Text.Trim() == text && candidate.Scopes.Count > 0);
        else Assert.True(token?.Has(scope), $"'{text}' is {(token == null ? "no token of its own" : string.Join(' ', token.Scopes))}.");
    }

    [Theory]
    [InlineData("x = 1_000", "1_000")]
    [InlineData("x = 0b101", "0b101")]
    [InlineData("x += 1", "+=")]
    public void WhatTheLanguageDoesNotHaveIsNotOneToken(string source, string text)
    {
        Assert.DoesNotContain(Tokenize(source), token => token.Text == text);
    }

    [Fact]
    public void KnowsEveryKeywordAndOperatorOfTheLanguage()
    {
        for (var type = NebraLexer.AND; type <= NebraLexer.AT; type++)
        {
            if (type is NebraLexer.DCOLON) continue;

            var text = NebraLexer.DefaultVocabulary.GetLiteralName(type).Trim('\'');
            var token = Tokenize($"a {text} a").Single(token => token.Column == 2);
            Assert.True(token.Text.Trim() == text && (KeywordScopes.Any(token.Has) || OperatorScopes.Any(token.Has)), $"'{text}' is '{token.Text}' {string.Join(' ', token.Scopes)}.");
        }
    }

    [Fact]
    public void AgreesWithTheLexerOnTheFilesOfTheRepository()
    {
        var differences = new List<string>();
        foreach (var path in ExtensionFiles.NebraSources())
        {
            var text = File.ReadAllText(path).ReplaceLineEndings("\n");
            var coloured = Tokenize(text).ToLookup(token => token.Line);
            var tokens = new NebraLexer(new AntlrInputStream(text)).GetAllTokens();
            var contextual = ContextualKeywords.In(tokens.Select(token => new SourceToken(token.Type, token.Text, token.Line, token.Column, token.StartIndex)).Where(token => !token.IsComment).ToList())
                .Select(token => token.Start).ToHashSet();

            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index];
                var at = coloured[token.Line].LastOrDefault(candidate => candidate.Column <= token.Column && token.Column < candidate.Column + candidate.Text.Length);
                if (!Agrees(token, index == 0 ? null : tokens[index - 1], contextual.Contains(token.StartIndex), at))
                {
                    differences.Add($"{Path.GetFileName(path)}:{token.Line}: '{token.Text}' is '{at?.Text}' {string.Join(' ', at?.Scopes ?? [])}");
                }
            }
        }

        Assert.True(differences.Count == 0, $"{differences.Count} tokens differ:\n{string.Join('\n', differences.Take(20))}");
    }

    private static bool Agrees(IToken token, IToken? previous, bool isContextualKeyword, ScopedText? coloured)
    {
        var isMember = previous?.Type is NebraLexer.DOT or NebraLexer.QDOT or NebraLexer.COLON or NebraLexer.FUNCTION;
        var isNamedAsKeyword = coloured != null && KeywordScopes.Any(coloured.Has);
        return token.Type switch
        {
            NebraLexer.LINE_COMMENT or NebraLexer.LONG_COMMENT or NebraLexer.SHEBANG => coloured!.Has("comment"),
            NebraLexer.NORMAL_STRING or NebraLexer.CHAR_STRING or NebraLexer.LONG_STRING => coloured!.Has("string.quoted"),
            NebraLexer.INTERP_STRING => coloured!.Has("string.interpolated"),
            NebraLexer.INT or NebraLexer.HEX or NebraLexer.FLOAT or NebraLexer.HEX_FLOAT => coloured!.Has("constant.numeric") && coloured.Text == token.Text,
            NebraLexer.NAME => isNamedAsKeyword == (isContextualKeyword || coloured!.Has("storage.modifier.attribute") || token.Text == "self"),
            >= NebraLexer.AND and < NebraLexer.ELLIPSIS => isMember || coloured!.Text.Trim() == token.Text && (isNamedAsKeyword || coloured.Has("variable.other.property")),
            NebraLexer.DCOLON => true,
            >= NebraLexer.ELLIPSIS and <= NebraLexer.AT => OperatorScopes.Any(coloured!.Has) || coloured!.Has("keyword.operator.overload"),
            _ => true
        };
    }

    private static List<ScopedText> Tokenize(string source) => new TextMateGrammar(Source).Tokenize(source);
}
