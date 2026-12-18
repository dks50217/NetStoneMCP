namespace NetStoneMCP.Model;

public sealed record SearchPage<T>(int Total, IReadOnlyList<T> Results, int? NextOffset)
{
    public bool HasMore => NextOffset.HasValue;
}
