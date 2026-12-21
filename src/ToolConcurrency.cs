using System.Security.Claims;

namespace NetStoneMCP;

// One instance per server. Only active authenticated callers occupy dictionary entries.
internal sealed class ToolConcurrency(int totalLimit, int callerLimit)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _active = new(StringComparer.Ordinal);
    private int _total;

    public IDisposable? TryAcquire(ClaimsPrincipal? user)
    {
        var caller = user?.Identity is { IsAuthenticated: true } identity ? identity.Name : null;
        lock (_gate)
        {
            if (_total >= totalLimit) return null;
            if (caller != null)
            {
                var count = _active.GetValueOrDefault(caller);
                if (count >= callerLimit) return null;
                _active[caller] = count + 1;
            }
            _total++;
            return new Lease(this, caller);
        }
    }

    private sealed class Lease(ToolConcurrency owner, string? caller) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._total--;
                if (caller != null && --owner._active[caller] == 0) owner._active.Remove(caller);
            }
        }
    }
}
