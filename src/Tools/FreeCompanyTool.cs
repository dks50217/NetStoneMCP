using ModelContextProtocol.Server;
using NetStoneMCP.Services;
using NetStoneMCP.Model;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class FreeCompanyTool(INetStoneService netStone, ToolCache cache)
    {
        [McpServerTool(Name = "get_fc_information", Title = "Free Company",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find a Free Company (FC) by name and world.")]
        public async Task<FreeCompanyDto?> GetFCInformation(
            [Description("Free Company name.")] string name,
            [Description("World, e.g. Bahamut.")] string world,
            CancellationToken cancellationToken = default
        )
        {
            var fc = await netStone.GetFCInformation(name, world, cancellationToken);
            if (fc?.Id is not { Length: > 0 } id) return null;
            return new FreeCompanyDto(id, fc.Name, fc.Server, fc.Datacenter, fc.ActiveMembers,
                fc.RecruitmentOpen, fc.Formed, fc.EstateBuild.ToString(), fc.GrandCompany, fc.ActiveText);
        }

        [McpServerTool(Name = "get_fc_members", Title = "FC members",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List FC members and ranks. Pass results[].id as characterId to character tools.")]
        public async Task<SearchPage<FcMemberDto>?> GetFCMembers(
            [Description("Free Company name.")] string name,
            [Description("World, e.g. Bahamut.")] string world,
            [Range(0, int.MaxValue), Description(Pagination.OffsetDescription)] int offset = 0,
            [Range(1, Pagination.MaxLimit)] int limit = Pagination.DefaultLimit,
            [Description("Part of a character name, case-insensitive.")] string? memberName = null,
            [Description("Exact rank within the Free Company, case-insensitive.")] string? freeCompanyRank = null,
            [Description("Exact Grand Company rank, case-insensitive.")] string? rank = null,
            CancellationToken cancellationToken = default)
        {
            var page = new Pagination(offset, limit);
            var members = await GetRosterAsync(name.Trim(), world.Trim(), cancellationToken);
            if (members is null) return null;

            memberName = memberName?.Trim();
            freeCompanyRank = freeCompanyRank?.Trim();
            rank = rank?.Trim();
            return page.Apply(members.Where(m =>
                (string.IsNullOrEmpty(memberName) || m.Name?.Contains(memberName, StringComparison.OrdinalIgnoreCase) == true) &&
                (string.IsNullOrEmpty(freeCompanyRank) || string.Equals(m.FreeCompanyRank, freeCompanyRank, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(rank) || string.Equals(m.Rank, rank, StringComparison.OrdinalIgnoreCase))));
        }

        // Lodestone paginates independently of the MCP client. Cache only complete, compact rosters.
        private Task<List<FcMemberDto>?> GetRosterAsync(string name, string world, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var key = ("FcRoster", name.ToUpperInvariant(), world.ToUpperInvariant());
            return cache.GetAsync(key, cache.Settings.RosterSeconds, token => LoadRosterAsync(name, world, token), ct);
        }

        private async Task<List<FcMemberDto>?> LoadRosterAsync(string name, string world, CancellationToken ct)
        {
            var id = (await netStone.GetFCInformation(name, world, ct))?.Id;
            if (string.IsNullOrEmpty(id)) return null;

            var members = new List<FcMemberDto>();
            try
            {
                var page = await netStone.GetFCMembers(id, 1, ct);
                if (page is null) return null;
                if (!page.HasResults) return members;
                var pages = page.NumPages;
                if (pages < 1) throw new InvalidDataException();
                for (var number = 1; number <= pages; number++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (number > 1) page = await netStone.GetFCMembers(id, number, ct);
                    if (page is null || page.CurrentPage != number || page.NumPages != pages)
                        throw new InvalidDataException();
                    members.AddRange(page.Members.Select(m => new FcMemberDto(m.Name, m.Id, m.Rank, m.FreeCompanyRank)));
                }
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, ct))
            {
                throw new UpstreamException("Lodestone", ex);
            }
            return members;
        }
    }
}
