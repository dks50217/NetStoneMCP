namespace NetStoneMCP.Model;

public sealed record LinkshellDto(
    string Id, string Name, IReadOnlyList<LinkshellMemberDto> Members,
    bool HasResults, int CurrentPage, int NumPages, string? DataCenter = null);

public sealed record LinkshellMemberDto(
    string? Id = null, string? Name = null, string? Server = null, string? Rank = null, string? LinkshellRank = null);
