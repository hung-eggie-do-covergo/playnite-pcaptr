using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PCaptr.Playnite;
using Xunit;

public class SharingTests
{
    static ApiSettings Settings() => new()
    {
        Sharing = new Dictionary<string, ApiTarget>
        {
            ["youtube"] = new() { Configured = true, Available = true },
            ["discord"] = new() { Configured = true, Available = true, Screenshots = true },
            ["onedrive"] = new() { Configured = true, Available = false, Screenshots = true },
            ["immich"] = new() { Configured = false, Available = true, Screenshots = true },
            ["fireshare"] = new() { Configured = true, Available = true },
        },
    };

    [Fact]
    public void TargetsAreConfiguredAvailableAndTakeTheItem()
    {
        var clip = new ApiItem { Id = "c", Shares = new() { new() { Target = "fireshare", Url = "https://f/1" } } };
        var t = Sharing.Targets(Settings(), clip);
        Assert.Equal(new[] { "discord", "youtube", "fireshare" }, t.Select(x => x.Id));
        Assert.Equal("https://f/1", t.Single(x => x.Id == "fireshare").ExistingUrl);
        Assert.Null(t.Single(x => x.Id == "discord").ExistingUrl);
        Assert.Equal("YouTube", t[1].Label);

        var shot = new ApiItem { Id = "s", Kind = "screenshot" };
        Assert.Equal(new[] { "discord" }, Sharing.Targets(Settings(), shot).Select(x => x.Id));
        Assert.Empty(Sharing.Targets(new ApiSettings(), shot));
    }

    [Fact]
    public void LengthsEndAtTheClipsEnd()
    {
        var l = Sharing.Lengths(new ApiItem { DurationS = 90 });
        Assert.Equal(new[] { "Whole clip", "Last 30 s", "Last 15 s" }, l.Select(x => x.Label));
        Assert.Null(l[0].InS);
        Assert.Equal(60, l[1].InS);
        Assert.Equal(90, l[1].OutS);
        Assert.Equal(new[] { "Whole clip", "Last 15 s" }, Sharing.Lengths(new ApiItem { DurationS = 20 }).Select(x => x.Label));
        Assert.Single(Sharing.Lengths(new ApiItem { Kind = "screenshot" }));
    }

    class Handler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond;
        public readonly List<string> Seen = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Seen.Add($"{req.Method} {req.RequestUri.AbsolutePath}");
            return Task.FromResult(Respond(req));
        }
    }

    static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body) };

    static (JobRunner, Handler) Runner(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var h = new Handler { Respond = respond };
        var lockFile = new LockResult { Status = LockStatus.Ok, Lock = new ClipdLockFile { Port = 5000, Token = "t" } };
        return (new JobRunner(new ClipdClient(() => lockFile, null, h), TimeSpan.FromMilliseconds(1)), h);
    }

    [Fact]
    public async Task ShareReportsProgressThenTheLink()
    {
        var polls = 0;
        var (runner, h) = Runner(req => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.Accepted, @"{""job_id"":""j1""}")
            : ++polls < 3
                ? Json(HttpStatusCode.OK, @"{""type"":""job_progress"",""job_id"":""j1"",""phase"":""uploading"",""progress"":0.5}")
                : Json(HttpStatusCode.OK, @"{""type"":""job_progress"",""job_id"":""j1"",""phase"":""done"",""progress"":1,""url"":""https://x/1"",""reused"":true,""note"":""n""}"));
        var seen = new List<string>();
        var r = await runner.ShareAsync(new ApiItem { Id = "v1-a" }, "discord", s => seen.Add(s.Phase), CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal("https://x/1", r.Url);
        Assert.True(r.Reused);
        Assert.Contains("uploading", seen);
        Assert.Equal("POST /v1/clips/v1-a/shares", h.Seen[0]);
        Assert.Equal("GET /v1/jobs/j1", h.Seen[1]);
    }

    [Fact]
    public async Task RefusalAndFailureCarryClipdsCodeAndMessage()
    {
        var (runner, _) = Runner(_ => Json(HttpStatusCode.Forbidden, @"{""error"":{""code"":""pro_required"",""message"":""Needs Pro""}}"));
        var r = await runner.ShareAsync(new ApiItem { Id = "s", Kind = "screenshot" }, "onedrive", null, CancellationToken.None);
        Assert.Equal("pro_required", r.Code);
        Assert.Equal("Needs Pro", r.Message);

        (runner, _) = Runner(req => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.Accepted, @"{""job_id"":""j""}")
            : Json(HttpStatusCode.OK, @"{""type"":""job_failed"",""job_id"":""j"",""code"":""too_large"",""message"":""Trim it""}"));
        r = await runner.ShareAsync(new ApiItem { Id = "c" }, "discord", null, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal("too_large", r.Code);
    }

    [Fact]
    public async Task UnknownJobEndsInsteadOfHanging()
    {
        var (runner, _) = Runner(req => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.Accepted, @"{""job_id"":""j""}")
            : Json(HttpStatusCode.NotFound, @"{""error"":{""code"":""not_found"",""message"":""No job j""}}"));
        var r = await runner.ShareAsync(new ApiItem { Id = "c" }, "discord", null, CancellationToken.None);
        Assert.Equal("not_found", r.Code);
    }

    [Fact]
    public async Task CancelSendsDeleteOnce()
    {
        using var cts = new CancellationTokenSource();
        var deleted = false;
        var (runner, h) = Runner(req =>
        {
            if (req.Method == HttpMethod.Post) return Json(HttpStatusCode.Accepted, @"{""job_id"":""j""}");
            if (req.Method == HttpMethod.Delete) { deleted = true; return new HttpResponseMessage(HttpStatusCode.NoContent); }
            cts.Cancel();
            return deleted
                ? Json(HttpStatusCode.OK, @"{""type"":""job_failed"",""job_id"":""j"",""code"":""cancelled"",""message"":""Cancelled""}")
                : Json(HttpStatusCode.OK, @"{""type"":""job_progress"",""job_id"":""j"",""phase"":""uploading"",""progress"":0.1}");
        });
        var r = await runner.ShareAsync(new ApiItem { Id = "c" }, "youtube", null, cts.Token);
        Assert.Equal("cancelled", r.Code);
        Assert.Single(h.Seen, s => s == "DELETE /v1/jobs/j");
    }

    [Fact]
    public async Task TrimGivesTheNewClip()
    {
        var (runner, h) = Runner(req => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.Accepted, @"{""job_id"":""t1"",""trim"":{""in_s"":59.0,""out_s"":90.0}}")
            : Json(HttpStatusCode.OK, @"{""type"":""job_progress"",""job_id"":""t1"",""kind"":""trim"",""progress"":1.0,""output_clip_id"":""v1-new""}"));
        var r = await runner.TrimAsync("v1-a", 60, 90, null, CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal("v1-new", r.OutputClipId);
        Assert.Equal("POST /v1/clips/v1-a/trims", h.Seen[0]);
    }
}
