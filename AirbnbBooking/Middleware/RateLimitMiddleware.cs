using System.Collections.Concurrent;
using System.Net;
using AirbnbBooking.Models;

namespace AirbnbBooking.Middleware
{
    public class RateLimitTelemetry
    {
        private long _totalRequestsChecked;
        private long _totalRequestsBlocked;

        public long TotalRequestsChecked => Interlocked.Read(ref _totalRequestsChecked);
        public long TotalRequestsBlocked => Interlocked.Read(ref _totalRequestsBlocked);
        public DateTime? LastBlockedAt { get; set; }
        public string? LastBlockedIp { get; set; }
        public string? LastBlockedPath { get; set; }

        public long IncrementChecked() => Interlocked.Increment(ref _totalRequestsChecked);
        public long IncrementBlocked() => Interlocked.Increment(ref _totalRequestsBlocked);
    }

    /// <summary>
    /// Module 8: Sliding-window API & sensitive-endpoint rate limiting and brute-force defense middleware.
    /// </summary>
    public class RateLimitMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly IConfiguration _config;
        private readonly RateLimitTelemetry _telemetry;

        private static readonly ConcurrentDictionary<string, Queue<DateTime>> _buckets = new();
        private static int _pruneCounter;

        private static readonly string[] SensitivePostPrefixes =
        [
            "/Account/Login",
            "/Account/Register",
            "/Account/ForgotPassword",
            "/Account/ResetPassword",
            "/Account/VerifyEmail",
            "/Account/ResendOtp",
            "/Account/ChangePassword",
            "/Account/VerifyPasswordChange",
            "/Account/ResendPasswordChangeOtp",
            "/Booking/Create",
            "/Payment/Process"
        ];

        private static readonly string[] SensitiveAnyMethodPrefixes =
        [
            "/Account/VerifyEmailLink",
            "/Account/VerifyPasswordChangeLink"
        ];

        public RateLimitMiddleware(RequestDelegate next, IConfiguration config, RateLimitTelemetry telemetry)
        {
            _next = next;
            _config = config;
            _telemetry = telemetry;
        }

        public static void ResetBucketsForTesting() => _buckets.Clear();

        public async Task InvokeAsync(HttpContext context)
        {
            string path = context.Request.Path.Value ?? "/";

            // Skip static files and SignalR negotiation
            if (path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/images/", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                await _next(context);
                return;
            }

            int windowSec = int.TryParse(_config["Security:RateLimitWindowSeconds"], out int w) ? w : 60;
            int generalMax = int.TryParse(_config["Security:RateLimitMaxRequests"], out int g) ? g : 120;
            int sensitiveMax = int.TryParse(_config["Security:SensitiveEndpointMaxRequests"], out int s) ? s : 15;

            string? matchedSensitivePrefix = MatchSensitivePrefix(path, context.Request.Method);
            bool isSensitive = matchedSensitivePrefix != null;

            string ip = context.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            string bucketKey = isSensitive ? $"SENSITIVE:{ip}:{matchedSensitivePrefix!.ToLowerInvariant()}" : $"GEN:{ip}";
            int limit = isSensitive ? sensitiveMax : generalMax;

            _telemetry.IncrementChecked();

            var now = DateTime.UtcNow;
            var cutoff = now.AddSeconds(-windowSec);
            var queue = _buckets.GetOrAdd(bucketKey, _ => new Queue<DateTime>());
            bool blocked = false;
            int remaining;

            lock (queue)
            {
                while (queue.Count > 0 && queue.Peek() < cutoff)
                {
                    queue.Dequeue();
                }

                if (queue.Count >= limit)
                {
                    blocked = true;
                    remaining = 0;
                }
                else
                {
                    queue.Enqueue(now);
                    remaining = Math.Max(0, limit - queue.Count);
                }
            }

            // Periodically prune expired buckets to bound memory usage
            if (Interlocked.Increment(ref _pruneCounter) % 200 == 0 || _buckets.Count > 1000)
            {
                PruneExpiredBuckets(cutoff);
            }

            context.Response.Headers["X-RateLimit-Limit"] = limit.ToString();
            context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString();
            context.Response.Headers["X-RateLimit-Window"] = $"{windowSec}s";

            if (blocked)
            {
                _telemetry.IncrementBlocked();
                _telemetry.LastBlockedAt = DateTime.Now;
                _telemetry.LastBlockedIp = ip;
                _telemetry.LastBlockedPath = path;

                // Log rate-limit security event to database audit log (captures authenticated actor)
                try
                {
                    var db = context.RequestServices.GetService<DB>();
                    var helper = context.RequestServices.GetService<Helper>();
                    if (db != null && helper != null)
                    {
                        helper.LogAudit(
                            db,
                            helper.GetCurrentUserId(),
                            helper.GetCurrentUserEmail(),
                            "Security",
                            "RateLimitExceeded",
                            $"Blocked excessive requests ({limit}/{windowSec}s) on {path} from IP {ip}.",
                            severity: "Critical");
                    }
                }
                catch { }

                string encodedPath = WebUtility.HtmlEncode(path);
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync($@"
                    <!DOCTYPE html><html><head><title>429 Too Many Requests</title>
                    <style>body{{font-family:Inter,system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;background:#f8fafc;color:#0f172a;}}
                    .card{{background:#fff;padding:2.5rem;border-radius:16px;box-shadow:0 12px 32px rgba(0,0,0,.08);max-width:460px;text-align:center;}}
                    h1{{color:#ff385c;margin-top:0;}} a{{display:inline-block;margin-top:1rem;padding:.75rem 1.5rem;background:#0f172a;color:#fff;text-decoration:none;border-radius:10px;}}</style></head>
                    <body><div class='card'><h1>429 — Slow Down</h1>
                    <p>Our brute-force &amp; rate-limit protection temporarily paused requests from your IP on <code>{encodedPath}</code>.</p>
                    <p style='color:#64748b;font-size:.9rem;'>Please wait {windowSec} seconds and try again.</p>
                    <a href='/'>Return Home</a></div></body></html>");
                return;
            }

            await _next(context);
        }

        private static string? MatchSensitivePrefix(string path, string method)
        {
            static bool PathMatches(string requestPath, string prefix) =>
                requestPath.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                requestPath.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

            foreach (var p in SensitiveAnyMethodPrefixes)
            {
                if (PathMatches(path, p)) return p;
            }

            if (HttpMethods.IsPost(method))
            {
                foreach (var p in SensitivePostPrefixes)
                {
                    if (PathMatches(path, p)) return p;
                }
            }

            return null;
        }

        private static void PruneExpiredBuckets(DateTime cutoff)
        {
            foreach (var kvp in _buckets)
            {
                bool isEmpty;
                lock (kvp.Value)
                {
                    while (kvp.Value.Count > 0 && kvp.Value.Peek() < cutoff)
                    {
                        kvp.Value.Dequeue();
                    }
                    isEmpty = kvp.Value.Count == 0;
                }
                if (isEmpty)
                {
                    _buckets.TryRemove(kvp.Key, out _);
                }
            }
        }
    }
}
