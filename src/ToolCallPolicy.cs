using System.Diagnostics;
using System.Net;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NetStoneMCP.Services;

namespace NetStoneMCP;

internal static class ToolCallPolicy
{
    // Factory-created handlers are pooled. Keep the counter with the asynchronous
    // tool invocation so parallel recipe lookups share it, even across HTTP clients.
    private static readonly AsyncLocal<Budget?> Current = new();
    private const int RequestLimit = 40;
    private sealed class Budget
    {
        public int Remaining = RequestLimit;
        public int CacheHits;
        public int CacheMisses;
        public long RetryAfterSeconds;
    }

    internal static void RecordCacheLookup(bool hit)
    {
        if (Current.Value is not { } budget) return;
        if (hit) Interlocked.Increment(ref budget.CacheHits);
        else Interlocked.Increment(ref budget.CacheMisses);
    }

    private static CallToolResult Error(string text) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = text }]
    };

    public static McpRequestFilter<CallToolRequestParams, CallToolResult> Apply(TimeSpan timeout, ToolConcurrency concurrency) =>
        next => async (context, cancellationToken) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            var budget = Current.Value = new Budget();
            var started = Stopwatch.GetTimestamp();
            var outcome = "error";
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var lease = concurrency.TryAcquire(context.User);
                if (lease == null)
                {
                    outcome = "busy";
                    return Error("Too many tools are running. Retry in 2 seconds with fewer parallel calls.");
                }
                if (ToolInputLimits.Validate(context) is string error) return Error(error);
                var result = await next(context, deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                outcome = result.IsError == true ? "error" : "ok";
                return result;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                outcome = "timeout";
                return Error("Tool timed out. Retry later or request fewer items.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                outcome = "cancelled";
                throw;
            }
            finally
            {
                Current.Value = null;
                McpActivity.ToolCompleted(context, outcome, Stopwatch.GetElapsedTime(started),
                    RequestLimit - Math.Max(0, budget.Remaining), budget.CacheHits, budget.CacheMisses);
            }
        };

    internal sealed class RequestLimitHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var budget = Current.Value;
            if (budget != null)
            {
                var retryAfter = Volatile.Read(ref budget.RetryAfterSeconds);
                if (retryAfter > 0) throw new RateLimitException(retryAfter);
                if (Interlocked.Decrement(ref budget.Remaining) < 0)
                    throw new McpException("External request limit reached. Try fewer items or a simpler query.");
            }

            var response = await base.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;

            using (response)
            {
                var header = response.Headers.RetryAfter;
                var delay = header?.Delta ?? (header?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(1);
                var seconds = Math.Max(1, (long)Math.Ceiling(delay.TotalSeconds));
                if (budget != null) Volatile.Write(ref budget.RetryAfterSeconds, seconds);
                throw new RateLimitException(seconds);
            }
        }
    }
}
