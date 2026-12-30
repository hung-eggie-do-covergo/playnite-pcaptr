using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PCaptr.Playnite;
using Xunit;

public class ClientTests
{
    class Handler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        public readonly List<(HttpRequestMessage Req, string Body)> Seen = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Seen.Add((req, req.Content == null ? null : await req.Content.ReadAsStringAsync(ct)));
            return await Respond(req, ct);
        }
    }

    static LockResult Running => new() { Status = LockStatus.Ok, Lock = new ClipdLockFile { Port = 50123, Token = "t0k" } };

    [Fact]
    public async Task PostsWithTokenToLockPort()
    {
        var h = new Handler();
        var c = new ClipdClient(() => Running, null, h);
        var r = await c.PostAsync(ClipdRoutes.GameStarted, new GameEvent { GameId = "g", Name = "n" });
        Assert.Equal(SendResult.Sent, r);
        var (req, body) = Assert.Single(h.Seen);
        Assert.Equal("http://127.0.0.1:50123/v1/games/started", req.RequestUri.ToString());
        Assert.Equal("Bearer", req.Headers.Authorization.Scheme);
        Assert.Equal("t0k", req.Headers.Authorization.Parameter);
        Assert.Equal("application/json", req.Content.Headers.ContentType.MediaType);
        Assert.Contains("\"game_id\":\"g\"", body);
    }

    [Fact]
    public async Task NotRunningSendsNothing()
    {
        var h = new Handler();
        var logs = new List<string>();
        var c = new ClipdClient(() => new LockResult { Status = LockStatus.Stale, Detail = "pid 9 not running" }, logs.Add, h);
        Assert.Equal(SendResult.NotRunning, await c.PostAsync(ClipdRoutes.SaveClip, new SaveClipRequest()));
        Assert.Empty(h.Seen);
        Assert.Contains(logs, l => l.Contains("Stale"));
    }

    [Fact]
    public async Task RefusedConnectionIsLoggedNotThrown()
    {
        var h = new Handler { Respond = (_, _) => throw new HttpRequestException("connection refused") };
        var logs = new List<string>();
        var c = new ClipdClient(() => Running, logs.Add, h);
        Assert.Equal(SendResult.Failed, await c.PostAsync(ClipdRoutes.GameStopped, new GameEvent()));
        Assert.Contains(logs, l => l.Contains("refused"));
    }

    [Fact]
    public async Task SlowClipdTimesOut()
    {
        var h = new Handler { Respond = async (_, ct) => { await Task.Delay(5000, ct); return new HttpResponseMessage(HttpStatusCode.OK); } };
        var c = new ClipdClient(() => Running, null, h, TimeSpan.FromMilliseconds(200));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(SendResult.Failed, await c.PostAsync(ClipdRoutes.GameStarted, new GameEvent()));
        Assert.True(sw.ElapsedMilliseconds < 2000);
    }

    [Fact]
    public async Task ErrorBodyIsLogged()
    {
        var h = new Handler { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("{\"error\":\"no_game\",\"message\":\"no game running\"}") }) };
        var logs = new List<string>();
        var c = new ClipdClient(() => Running, logs.Add, h);
        Assert.Equal(SendResult.Rejected, await c.PostAsync(ClipdRoutes.SaveClip, new SaveClipRequest()));
        Assert.Contains(logs, l => l.Contains("409") && l.Contains("no game running"));
    }

    [Fact]
    public async Task LockReaderThrowingIsCaught()
    {
        var c = new ClipdClient(() => throw new UnauthorizedAccessException(), null, new Handler());
        Assert.Equal(SendResult.Failed, await c.PostAsync(ClipdRoutes.OpenUi, new OpenUiRequest()));
    }
}
