using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStone.Model.Parseables.CWLS;
using NetStone.Model.Parseables.Linkshell;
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
            ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find a cross-world linkshell (CWLS) and its members by data center.")]
        public async Task<LodestoneCrossworldLinkshell?> GetCrossworldLinkshellInformation(
            [Description("Linkshell name.")] string name,
            [Description("Data center, e.g. Mana.")] string dataCenter,
            CancellationToken cancellationToken = default
        )
        {
            var linkshell = await _netStoneService.GetCrossworldLinkshellId(name, dataCenter, cancellationToken);

            if (linkshell is null) return null;

            if (string.IsNullOrEmpty(linkshell.Id)) return null;

            return await _netStoneService.GetCrossworldLinkshell(linkshell.Id, cancellationToken);
        }

        [McpServerTool(Name = "get_linkshell_information", Title = "Linkshell",
            ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Look up a linkshell (LS) and its members.")]
        public async Task<LodestoneLinkshell?> GetLinkshellInformation(
            [Description("Linkshell name.")] string name,
            [Description("World or data center.")] string world,
            CancellationToken cancellationToken = default
        )
        {
            var linkshell = await _netStoneService.GetLinkshellId(name, world, cancellationToken);

            if (linkshell is null) return null;

            if (string.IsNullOrEmpty(linkshell.Id)) return null;

            return await _netStoneService.GetLinkshell(linkshell.Id, cancellationToken);
        }
    }
}
