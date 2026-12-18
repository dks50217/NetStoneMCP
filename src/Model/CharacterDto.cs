namespace NetStoneMCP.Model;

public sealed record CharacterDto(string CharacterId, CharacterProfileDto Character, string Race, string? Clan = null);

public sealed class CharacterProfileDto
{
    public required string Name { get; init; }
    public required string Server { get; init; }
    public required int ActiveClassJobLevel { get; init; }
    public string? ActiveClassJobIcon { get; init; }
    public Uri? Avatar { get; init; }
    public Uri? Portrait { get; init; }
    public string? Title { get; init; }
    public string? Race { get; init; }
    public string? Tribe { get; init; }
    public string? Gender { get; init; }
    public string? Nameday { get; init; }
    public string? GuardianDeityName { get; init; }
    public string? TownName { get; init; }
    public string? GrandCompanyName { get; init; }
    public string? GrandCompanyRank { get; init; }
    public SocialGroupDto? FreeCompany { get; init; }
    public SocialGroupDto? PvPTeam { get; init; }
    public string? Bio { get; init; }
}

public sealed record SocialGroupDto(string Id, string? Name = null);
