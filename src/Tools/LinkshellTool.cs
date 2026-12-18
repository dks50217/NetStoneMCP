using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.ComponentModel;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class LinkshellTool(INetStoneService netStone, ILogger<LinkshellTool> logger)
    {
        private readonly INetStoneService _netStoneService = netStone;
        private readonly ILogger<LinkshellTool> _logger = logger;

        [McpServerTool(Name = "get_crossworld_linkshell_information", Title = "Cross-world linkshell",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find a cross-world linkshell (CWLS) and its members by data center.")]
        public async Task<LinkshellDto?> GetCrossworldLinkshellInformation(
            [Description("Linkshell name.")] string name,
            [Description("Data center, e.g. Mana.")] string dataCenter,
            CancellationToken cancellationToken = default
        )
        {
            var linkshell = await _netStoneService.GetCrossworldLinkshellId(name, dataCenter, cancellationToken);

            if (linkshell?.Id is not { Length: > 0 } id) return null;
            var shell = await _netStoneService.GetCrossworldLinkshell(id, cancellationToken);
            if (shell is null) return null;
            var members = shell.Members.Select(m => new LinkshellMemberDto(m.Id, m.Name, m.Server, m.Rank, m.LinkshellRank));
            return new LinkshellDto(id, shell.Name, members.ToList(), shell.HasResults, shell.CurrentPage, shell.NumPages, shell.DataCenter);
        }

        [McpServerTool(Name = "get_linkshell_information", Title = "Linkshell",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Look up a linkshell (LS) and its members.")]
        public async Task<LinkshellDto?> GetLinkshellInformation(
            [Description("Linkshell name.")] string name,
            [Description("World or data center.")] string world,
            CancellationToken cancellationToken = default
        )
        {
            var linkshell = await _netStoneService.GetLinkshellId(name, world, cancellationToken);

            if (linkshell?.Id is not { Length: > 0 } id) return null;
            var shell = await _netStoneService.GetLinkshell(id, cancellationToken);
            if (shell is null) return null;
            var members = shell.Members.Select(m => new LinkshellMemberDto(m.Id, m.Name, m.Server, m.Rank, m.LinkshellRank));
            return new LinkshellDto(id, shell.Name, members.ToList(), shell.HasResults, shell.CurrentPage, shell.NumPages);
        }
    }
}
