using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace PCaptr.Playnite
{
    public enum SendResult { Sent, NotRunning, Rejected, Failed }

    /// <summary>Posts to clipd. Never throws and never waits longer than the timeout.</summary>
    public class ClipdClient
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

        readonly Func<LockResult> findLock;
        readonly HttpClient http;
        readonly Action<string> log;

        public ClipdClient(Func<LockResult> findLock, Action<string> log, HttpMessageHandler handler = null, TimeSpan? timeout = null)
        {
            this.findLock = findLock;
            this.log = log ?? (_ => { });
            http = new HttpClient(handler ?? new HttpClientHandler { UseProxy = false, UseCookies = false })
            {
                Timeout = timeout ?? DefaultTimeout,
            };
        }

        public async Task<SendResult> PostAsync<T>(string route, T body) => (await SendAsync<object>(HttpMethod.Post, route, body).ConfigureAwait(false)).Result;

        public Task<ApiResult<T>> GetAsync<T>(string route) where T : class => SendAsync<T>(HttpMethod.Get, route, null);

        /// <summary>One request; the answer parsed as <typeparamref name="T"/> on success (object: not parsed).</summary>
        public async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string route, object body) where T : class
        {
            var r = new ApiResult<T>();
            try
            {
                // Read every time: clipd may have restarted on a new port.
                var found = findLock();
                if (!found.Ok)
                {
                    log($"clipd not running ({found.Status}{(found.Detail != null ? ": " + found.Detail : "")}), skipped {route}");
                    r.Result = SendResult.NotRunning;
                    return r;
                }
                using (var req = new HttpRequestMessage(method, new Uri(found.BaseUri, route)))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", found.Lock.Token);
                    if (body != null) req.Content = new StringContent(Payloads.ToJson(body), Encoding.UTF8, "application/json");
                    using (var res = await http.SendAsync(req).ConfigureAwait(false))
                    {
                        r.Status = (int)res.StatusCode;
                        var bytes = res.Content == null ? new byte[0] : await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (res.IsSuccessStatusCode)
                        {
                            if (typeof(T) == typeof(byte[])) r.Value = (T)(object)bytes;
                            else if (typeof(T) != typeof(object) && bytes.Length > 0) r.Value = Payloads.FromJson<T>(Encoding.UTF8.GetString(bytes));
                            r.Result = SendResult.Sent;
                            return r;
                        }
                        var text = Encoding.UTF8.GetString(bytes);
                        var err = ErrorText(text);
                        r.Code = err.Code;
                        r.Message = err.Message;
                        log($"clipd refused {route}: {r.Status} {r.Message}");
                        r.Result = SendResult.Rejected;
                        return r;
                    }
                }
            }
            catch (Exception e)
            {
                // Refused connection = stale lock file; timeout = clipd busy. Both are fine to drop.
                log($"clipd unreachable for {route}: {e.GetBaseException().Message}");
                r.Result = SendResult.Failed;
                r.Message = e.GetBaseException().Message;
                return r;
            }
        }

        // net462 has no ValueTuple, hence the small class.
        static ClipdErrorInfo ErrorText(string body)
        {
            try
            {
                var e = Payloads.FromJson<ClipdErrorBody>(body).Error;
                if (e != null) return new ClipdErrorInfo { Code = e.Code, Message = e.Message ?? e.Code };
            }
            catch (Exception) { }
            try
            {
                var e = Payloads.FromJson<ClipdError>(body);
                return new ClipdErrorInfo { Code = e?.Error, Message = e?.Message ?? e?.Error ?? body };
            }
            catch (Exception) { return new ClipdErrorInfo { Message = body.Length > 200 ? body.Substring(0, 200) : body }; }
        }
    }

    public class ApiResult<T>
    {
        public SendResult Result;
        public int Status;
        public T Value;
        /// <summary>clipd's error code (not_configured, pro_required, …) when it refused.</summary>
        public string Code;
        /// <summary>User-facing message: clipd's, or why it couldn't be reached.</summary>
        public string Message;

        public bool Ok => Result == SendResult.Sent;
    }
}
