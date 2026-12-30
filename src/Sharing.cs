using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PCaptr.Playnite
{
    public class ShareTarget
    {
        public string Id;
        public string Label;
        /// <summary>The item's link there already; sharing again only copies it.</summary>
        public string ExistingUrl;
    }

    public class LengthChoice
    {
        public string Label;
        /// <summary>Null for the whole clip.</summary>
        public double? InS, OutS;
    }

    /// <summary>The share flow without any UI: which targets, which length, and running the clipd jobs.</summary>
    public static class Sharing
    {
        static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            ["discord"] = "Discord", ["youtube"] = "YouTube", ["onedrive"] = "OneDrive", ["google_drive"] = "Google Drive",
            ["dropbox"] = "Dropbox", ["fireshare"] = "Fireshare", ["immich"] = "Immich",
        };

        public static string Label(string target) => target != null && Labels.TryGetValue(target, out var l) ? l : target;

        /// <summary>Targets set up in PCaptr that take this item, in PCaptr's order.</summary>
        public static List<ShareTarget> Targets(ApiSettings settings, ApiItem item)
        {
            var order = Labels.Keys.ToList();
            return (settings?.Sharing ?? new Dictionary<string, ApiTarget>())
                .Where(kv => kv.Value != null && kv.Value.Configured && kv.Value.Available && (item.IsClip || kv.Value.Screenshots))
                .OrderBy(kv => order.IndexOf(kv.Key) is var i && i < 0 ? int.MaxValue : i)
                .Select(kv => new ShareTarget
                {
                    Id = kv.Key,
                    Label = Label(kv.Key),
                    ExistingUrl = item.Shares?.LastOrDefault(s => s.Target == kv.Key && !string.IsNullOrEmpty(s.Url))?.Url,
                })
                .ToList();
        }

        /// <summary>Whole clip, then the last 30 and 15 seconds when the clip is longer than that.</summary>
        public static List<LengthChoice> Lengths(ApiItem item)
        {
            var list = new List<LengthChoice> { new LengthChoice { Label = "Whole clip" } };
            if (!item.IsClip || !(item.DurationS is double d)) return list;
            foreach (var s in new[] { 30, 15 })
                if (d > s + 1) list.Add(new LengthChoice { Label = $"Last {s} s", InS = d - s, OutS = d });
            return list;
        }
    }

    public class JobResult
    {
        public bool Ok;
        public string Url;
        public string Note;
        public bool Reused;
        public string Code;
        public string Message;
        public string OutputClipId;

        public static JobResult Fail(string code, string message) => new JobResult { Code = code, Message = message };
    }

    /// <summary>Starts clipd jobs and polls GET /v1/jobs/{id} until they end.</summary>
    public class JobRunner
    {
        readonly ClipdClient api;
        readonly TimeSpan interval;

        public JobRunner(ClipdClient api, TimeSpan? interval = null)
        {
            this.api = api;
            this.interval = interval ?? TimeSpan.FromMilliseconds(500);
        }

        /// <summary>Trims a copy (never the original) and returns the new clip's id in <see cref="JobResult.OutputClipId"/>.</summary>
        public async Task<JobResult> TrimAsync(string clipId, double inS, double outS, Action<JobState> progress, CancellationToken ct)
        {
            var start = await api.SendAsync<JobStarted>(HttpMethod.Post, ClipdRoutes.Trim(clipId), new TrimRequest { InS = inS, OutS = outS }).ConfigureAwait(false);
            if (!start.Ok) return JobResult.Fail(start.Code, start.Message);
            var r = await WaitAsync(start.Value.JobId, progress, ct, cancellable: false).ConfigureAwait(false);
            if (r.Ok && r.OutputClipId == null) return JobResult.Fail("failed", "PCaptr didn't say which clip the trim made.");
            return r;
        }

        public async Task<JobResult> ShareAsync(ApiItem item, string target, Action<JobState> progress, CancellationToken ct)
        {
            var start = await api.SendAsync<JobStarted>(HttpMethod.Post, ClipdRoutes.Share(item), new ShareRequest { Target = target }).ConfigureAwait(false);
            if (!start.Ok) return JobResult.Fail(start.Code, start.Message);
            return await WaitAsync(start.Value.JobId, progress, ct, cancellable: true).ConfigureAwait(false);
        }

        async Task<JobResult> WaitAsync(string jobId, Action<JobState> progress, CancellationToken ct, bool cancellable)
        {
            var cancelSent = false;
            var misses = 0;
            while (true)
            {
                if (ct.IsCancellationRequested && cancellable && !cancelSent)
                {
                    // clipd answers with job_failed "cancelled", which ends the loop below.
                    cancelSent = true;
                    await api.SendAsync<object>(HttpMethod.Delete, ClipdRoutes.Job(jobId), null).ConfigureAwait(false);
                }
                var r = await api.GetAsync<JobState>(ClipdRoutes.Job(jobId)).ConfigureAwait(false);
                if (r.Ok && r.Value != null)
                {
                    misses = 0;
                    var s = r.Value;
                    if (s.Failed) return JobResult.Fail(s.Code ?? "failed", s.Message ?? "Failed.");
                    progress?.Invoke(s);
                    if (s.Done) return new JobResult { Ok = true, Url = s.Url, Note = s.Note, Reused = s.Reused == true, OutputClipId = s.OutputClipId };
                }
                // A new trim job has no event for a moment (404), a restarting clipd no answer; then give up.
                else if (r.Status == 404 && ++misses > 6) return JobResult.Fail("not_found", "PCaptr lost track of this job. See its log.");
                else if (r.Status != 404 && ++misses > 20) return JobResult.Fail("failed", r.Message ?? "PCaptr stopped answering.");
                await Task.Delay(interval).ConfigureAwait(false);
            }
        }
    }
}
