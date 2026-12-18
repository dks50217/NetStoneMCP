namespace NetStoneMCP.Model;

public sealed record FreeCompanyDto(
    string Id, string Name, string Server, string Datacenter, int ActiveMembers,
    bool RecruitmentOpen, DateTime Formed, string EstateBuild, string? GrandCompany = null, string? ActiveText = null);
