using ModelContextProtocol;
using NetStoneMCP.Model;

namespace NetStoneMCP.Tools;

internal readonly struct Pagination
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;
    public const string OffsetDescription = "Zero-based offset in filtered results. Use nextOffset for the next page.";

    private readonly int _offset;
    private readonly int _limit;

    public Pagination(int offset, int limit)
    {
        if (offset < 0)
            throw new McpException("offset must be zero or greater.");
        if (limit is < 1 or > MaxLimit)
            throw new McpException($"limit must be between 1 and {MaxLimit}.");

        _offset = offset;
        _limit = limit;
    }

    public SearchPage<T>? Apply<T>(IEnumerable<T>? matches, bool countOnly = false)
    {
        if (matches is null) return null;
        if (countOnly) return new(matches.Count(), [], null);

        // Count filtered matches in one pass and retain only the requested rows.
        var results = new List<T>();
        var total = 0;
        foreach (var match in matches)
        {
            if (total >= _offset && results.Count < _limit) results.Add(match);
            total++;
        }

        var end = _offset + results.Count;
        return new(total, results, end < total ? end : null);
    }
}
