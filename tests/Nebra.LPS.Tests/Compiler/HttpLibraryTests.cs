using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Nebra.LPS.Tests.Harness;
using Nebra.Runtime;
using Nebra.Runtime.Library;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The library <c>http</c>, called from Lua against a server of the test.</summary>
public sealed class HttpLibraryTests : IDisposable
{
    private HttpListener _listener = new();
    private string _url = "";

    public HttpLibraryTests()
    {
        while (!_listener.IsListening)
        {
            _url = $"http://127.0.0.1:{FreePort()}/";
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add(_url);
            try
            {
                _listener.Start();
            }
            catch (HttpListenerException)
            {
                _listener = new HttpListener();
            }
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public void Dispose() => _listener.Close();

    /// <summary>
    /// Runs a chunk that checks itself with <c>assert</c>, with the address of the server in
    /// <c>url</c>, while <paramref name="answer"/> replies to every request.
    /// </summary>
    private void Check(string lua, Action<HttpListenerContext> answer)
    {
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                var context = await _listener.GetContextAsync();
                answer(context);
                context.Response.Close();
            }
        });

        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun($"local url = [[{_url}]]\n{lua}", "=check"));
    }

    private static void Reply(HttpListenerContext context, byte[] body, string? contentType = null)
    {
        context.Response.ContentType = contentType;
        context.Response.OutputStream.Write(body);
    }

    [Fact]
    public void QueryAndHeadersDoNotDependOnTheLanguageOfTheMachine()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Check("""
                local response = http.get(url, { query = { n = 1.5, b = true, t = "ä&" }, headers = { ["X-Value"] = 2.5 } })
                assert(response.body:find("n=1.5", 1, true) and response.body:find("b=true", 1, true), response.body)
                assert(response.body:find("t=%C3%A4%26", 1, true), response.body)
                assert(response.body:find("|2.5", 1, true), response.body)
                """, context => Reply(context, Encoding.UTF8.GetBytes(context.Request.Url!.Query + "|" + context.Request.Headers["X-Value"])));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void ATimeoutIsNamed()
    {
        Check("""
            for _ = 1, 3 do
                local succeeded, message = pcall(http.get, url, { timeout = 0.1 })
                assert(not succeeded and message:find("timed out after 0.1 seconds", 1, true), message)
            end
            """, _ => Thread.Sleep(400));
    }

    [Fact]
    public void ATimeoutWithoutEndIsPossible()
    {
        Check("assert(http.get(url, { timeout = math.huge }).status == 200)", _ => { });
    }

    [Theory]
    [InlineData("timeout = 0", "the timeout has to be a number of seconds above 0, but it is 0")]
    [InlineData("timeout = -1.5", "the timeout has to be a number of seconds above 0, but it is -1.5")]
    [InlineData("timeout = 0/0", "the timeout has to be a number of seconds above 0")]
    [InlineData("timeout = 'soon'", "the timeout has to be a number of seconds above 0, but it is soon")]
    [InlineData("headers = { ['a b'] = 'x' }", "'a b' is no name of a header")]
    [InlineData("headers = { [''] = 'x' }", "'' is no name of a header")]
    [InlineData("headers = { ['X-Ä'] = 'x' }", "'X-Ä' is no name of a header")]
    [InlineData("headers = { ['X-A:'] = 'x' }", "'X-A:' is no name of a header")]
    [InlineData("headers = { ['X-A'] = 'x\\r\\nX-B: y' }", "the header 'X-A' holds a line break")]
    [InlineData("headers = { 'X-A: 1' }", "the option 'headers' has to be a table of names and their values")]
    [InlineData("query = 'a=1'", "the option 'query' has to be a table of names and their values")]
    [InlineData("query = { tag = { a = 1 } }", "the query parameter 'tag' has to be a text, a number or a boolean, but it is a table")]
    [InlineData("query = { tag = { 'a', { 'b' } } }", "the query parameter 'tag' has to be a text, a number or a boolean, but it is a table")]
    [InlineData("query = { tag = print }", "the query parameter 'tag' has to be a text, a number or a boolean, but it is a function")]
    [InlineData("query = { tag = console.spinner('x') }", "the query parameter 'tag' has to be a text, a number or a boolean, but it is an object")]
    [InlineData("headers = { Accept = { 'a', 'b' } }", "the header 'Accept' has to be a text, a number or a boolean, but it is a table")]
    [InlineData("headers = { Accept = print }", "the header 'Accept' has to be a text, a number or a boolean, but it is a function")]
    [InlineData("body = { a = 1 }", "the option 'body' has to be a text; a table is sent with the option 'json'")]
    [InlineData("body = print", "the option 'body' has to be a text, a number or a boolean, but it is a function")]
    [InlineData("json = { ['\\xff'] = 1 }", "the table has a key that is not valid UTF-8")]
    [InlineData("timeout = { 5 }", "the timeout has to be a number of seconds above 0, but it is a table")]
    public void OptionsThatCannotBeUsedAreErrors(string options, string message)
    {
        var requests = 0;
        Check($$"""
            for _, call in ipairs({ http.get, http.post, http.put, http.patch, http.delete }) do
                local succeeded, message = pcall(call, url, { {{options}} })
                assert(not succeeded and message:find([[{{message}}]], 1, true), message)
            end
            """, _ => requests++);
        Assert.Equal(0, requests);
    }

    [Fact]
    public void AListRepeatsAQueryParameter()
    {
        Check("""
            assert(http.get(url, { query = { tag = { "a", "b&", 3 } } }).body == "?tag=a&tag=b%26&tag=3")
            assert(http.get(url .. "?x=1", { query = { tag = { "a", true } } }).body == "?x=1&tag=a&tag=true")
            assert(http.get(url, { query = { tag = {} } }).body == "")
            assert(http.get(url, { query = { tag = "a\xffb-c" } }).body == "?tag=a%FFb-c")
            """, context => Reply(context, Encoding.UTF8.GetBytes(context.Request.RawUrl![1..])));
    }

    [Fact]
    public void ARequestDoesNotSendTheCookiesOfAnotherOne()
    {
        Check("""
            local first = http.get(url)
            assert(first.headers["Set-Cookie"] == "sid=secret", first.headers["Set-Cookie"])
            assert(http.get(url).body == "none" and http.getString(url) == "none")
            assert(http.get(url, { headers = { Cookie = "sid=own" } }).body == "sid=own")
            """, context =>
        {
            context.Response.Headers.Add("Set-Cookie", "sid=secret");
            Reply(context, Encoding.UTF8.GetBytes(context.Request.Headers["Cookie"] ?? "none"));
        });
    }

    [Fact]
    public void HeadersOfTheBodyAndEmptyOptionsAreFine()
    {
        Check("""
            assert(http.get(url, { headers = {}, query = {}, timeout = 5 }).ok)
            assert(http.get(url, { headers = { ["Content-Type"] = "text/plain", ["x-a.b~1"] = "a\tb" } }).body == "a\tb")
            assert(http.post(url, { body = "a", headers = { ["Content-Length"] = "17" } }).ok)
            """, context => Reply(context, Encoding.UTF8.GetBytes(context.Request.Headers["x-a.b~1"] ?? "")));
    }

    [Fact]
    public async Task AnInterruptedDownloadLeavesNoTemporaryFile()
    {
        if (!OperatingSystem.IsLinux()) return;

        using var workspace = new CommandLineWorkspace();
        workspace.Write("app/main.neb", $"http.download(\"{_url}\", \"file\")\n");
        workspace.Write("temporary/keep", "");
        workspace.Set("TMPDIR", workspace.PathOf("temporary"));
        using var command = workspace.Begin("app", "run", "main.neb");
        var context = await _listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(60));
        context.Response.ContentLength64 = 1000;
        context.Response.OutputStream.Write(new byte[10]);
        context.Response.OutputStream.Flush();
        command.WaitUntil(() => new DirectoryInfo($"/proc/{command.Process.Id}/fd").GetFiles().Any(file => file.LinkTarget?.Contains("nebra-download-", StringComparison.Ordinal) == true), "the temporary file");

        command.Signal("TERM");
        command.WaitForExit();

        Assert.Empty(Directory.GetFiles(workspace.PathOf("temporary"), "nebra-download-*"));
        Assert.False(workspace.Exists("app/file"));
    }

    [Fact]
    public void ADownloadThatBreaksOffKeepsTheFile()
    {
        var directory = Directory.CreateTempSubdirectory("nebra-download-test").FullName;
        var path = Path.Combine(directory, "file.txt");
        File.WriteAllText(path, "before");

        Check($$"""
            assert(not pcall(http.download, url .. "broken", [[{{path}}]]))
            local file = io.open([[{{path}}]]) assert(file:read("a") == "before") file:close()
            assert(http.download(url, [[{{path}}]]) == 3)
            """, context =>
        {
            context.Response.ContentLength64 = context.Request.Url!.AbsolutePath == "/broken" ? 100 : 3;
            context.Response.OutputStream.Write("new"u8);
            context.Response.OutputStream.Flush();
            if (context.Response.ContentLength64 == 100) context.Response.Abort();
        });

        Assert.Equal("new", File.ReadAllText(path));
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task ADownloadGivesUpOnAServerThatStopsSending()
    {
        using var directory = new TemporaryDirectory("nebra-download-test");
        var path = Path.Combine(directory.Path, "file.txt");
        File.WriteAllText(path, "before");
        var download = Task.Run(() => HTTP.Download(_url, path, TimeSpan.FromSeconds(0.3)));
        var context = await _listener.GetContextAsync();
        context.Response.ContentLength64 = 100;
        context.Response.OutputStream.Write(new byte[50]);
        context.Response.OutputStream.Flush();

        var error = await Assert.ThrowsAsync<TimeoutException>(() => download.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal($"the download of {_url} timed out: the server has sent nothing for 0.3 seconds", error.Message);
        Assert.Equal("before", File.ReadAllText(path));
    }

    [Fact]
    public async Task ADownloadMayTakeLongerThanItsLongestPause()
    {
        using var directory = new TemporaryDirectory("nebra-download-test");
        var path = Path.Combine(directory.Path, "file.txt");
        var download = Task.Run(() => HTTP.Download(_url, path, TimeSpan.FromSeconds(2)));
        var context = await _listener.GetContextAsync();
        context.Response.ContentLength64 = 8;
        for (var part = 0; part < 8; part++)
        {
            context.Response.OutputStream.WriteByte((byte)'a');
            context.Response.OutputStream.Flush();
            await Task.Delay(400);
        }

        Assert.Equal(8, await download.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal("aaaaaaaa", File.ReadAllText(path));
    }

    [Fact]
    public void ARequestIsLimitedAsAWhole()
    {
        Check("""
            local succeeded, message = pcall(http.get, url, { timeout = 0.5 })
            assert(not succeeded and message:find("timed out after 0.5 seconds", 1, true), message)
            """, context =>
        {
            context.Response.ContentLength64 = 20;
            for (var part = 0; part < 20; part++)
            {
                try
                {
                    context.Response.OutputStream.WriteByte((byte)'a');
                    context.Response.OutputStream.Flush();
                }
                catch (HttpListenerException)
                {
                    return;
                }

                Thread.Sleep(100);
            }
        });
    }

    [Fact]
    public void ABodyIsSentAndReceivedUnchanged()
    {
        Check("""
            assert(http.post(url, { body = "ä€" }).body == "ä€")
            assert(http.post(url, { body = "\0\xff\xfe" }).body == "\0\xff\xfe")
            assert(http.post(url, { json = { "ä", 9007199254740993 } }).body == '["ä",9007199254740993]')
            assert(http.postjson(url, { a = 1 }).body == '{"a":1}')
            """, context =>
        {
            using var body = new MemoryStream();
            context.Request.InputStream.CopyTo(body);
            Reply(context, body.ToArray());
        });
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("windows-1252")]
    [InlineData("utf-16")]
    public void TextInAnotherEncodingIsConverted(string charset)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.GetEncoding(charset);

        Check("assert(http.get(url).body == 'ä' and http.getString(url) == 'ä')",
            context => Reply(context, encoding.GetBytes("ä"), $"text/plain; charset={charset}"));
    }

    [Fact]
    public void HeadersOfTheBodyAreSent()
    {
        Check("""
            local headers = { ["Content-Type"] = "text/csv", ["Content-Language"] = "de", ["Content-Length"] = "99" }
            assert(http.post(url, { body = "a", headers = headers }).body == "text/csv|de|1")
            assert(http.get(url, { headers = headers }).status == 200)
            """, context => Reply(context, Encoding.UTF8.GetBytes(
                $"{context.Request.ContentType}|{context.Request.Headers["Content-Language"]}|{context.Request.ContentLength64}")));
    }

    [Fact]
    public void OptionsMayBeLeftOut()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "print(http.get(\"http://127.0.0.1/\", { timeout = 5 }).status)\nprint(http.post(\"http://127.0.0.1/\", { json = { a = 1 }, headers = { A = \"b\" } }).ok)\n"));

        Assert.Empty(build.Errors);
    }
}
