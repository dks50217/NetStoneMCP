namespace NetStoneMCP.Model;

public sealed record SearchPage<T>(int Total, IReadOnlyList<T> Results, int? NextOffset = null)
{
    public bool HasMore => NextOffset.HasValue;
}
