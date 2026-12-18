namespace NetStoneMCP.Model
{
    /// <param name="Rank">大國防聯軍階級（例如 Storm Captain）</param>
    /// <param name="FreeCompanyRank">部隊內階級（部隊自訂名稱）</param>
    public record FcMemberDto(string? Name = null, string? Id = null, string? Rank = null, string? FreeCompanyRank = null);
}
