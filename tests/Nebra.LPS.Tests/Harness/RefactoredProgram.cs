using System.Text.RegularExpressions;
using Nebra.LPS.Tests.Compiler;
using Nebra.Runtime;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Harness;

/// <summary>
/// Applies code actions to a program and runs it before and after, since an action that is
/// offered must not change what the program prints or how it ends.
/// </summary>
internal static class RefactoredProgram
{
    private const string Main = "src/main.neb";

    private const string CapturePrint = """
        local lines = {}
        function print(...)
            local line = {}
            for i = 1, select("#", ...) do line[i] = tostring((select(i, ...))) end
            lines[#lines + 1] = table.concat(line, " ")
        end
        function printed() return table.concat(lines, "\n") end
        """;

    /// <summary>
    /// The text of <c>src/main.neb</c> after the action whose title starts with <paramref name="title"/>,
    /// or null when it is not offered. The action is asked for between the markers <c>start</c> and
    /// <c>end</c>, or at <c>cursor</c>.
    /// </summary>
    public static async Task<string?> ApplyAsync(string title, string source, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync([(Main, source), .. files]);
        var diagnostics = await session.OpenAsync(Main);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var actions = source.Contains("{|cursor|}")
            ? await session.CodeActionsAtAsync("cursor")
            : await session.CodeActionsAtAsync("start", "end");

        var action = actions.SingleOrDefault(candidate => candidate.Title.StartsWith(title, StringComparison.Ordinal));
        if (action == null) return null;

        var changed = session.Apply(action.Edit)[Main];
        Assert.DoesNotContain(await session.ChangeAsync(Main, changed, 2), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(Run(session.Text(Main), files), Run(changed, files));
        return changed;
    }

    /// <summary>What the program prints, followed by the error it stops with, if any.</summary>
    public static string Run(string main, params (string Path, string Text)[] files)
    {
        var build = ProjectBuild.Run(null, [(Main, main), .. files]);
        Assert.Empty(build.Errors);

        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun(CapturePrint, "print"));
        var modules = files.Where(file => file.Path.EndsWith(".neb", StringComparison.Ordinal) && !file.Path.EndsWith(".d.neb", StringComparison.Ordinal))
            .Select(file => file.Path);
        foreach (var module in modules)
        {
            Assert.True(runtime.RegisterModule(Path.ChangeExtension(module["src/".Length..], null), build.Lua(module)));
        }

        var error = runtime.LoadAndRun(build.Lua(Main), "main");
        return $"{runtime.CallGlobalFunction("printed", [], out _)}\n{WithoutPlaces(error)}";
    }

    /// <summary>An error of Lua without the line and the variable it names, which an action may change.</summary>
    private static string? WithoutPlaces(string? error)
    {
        return error == null ? null : Regex.Replace(error, @"\S+:\d+: | \((local|field|global|upvalue) '.*'\)", "");
    }
}
