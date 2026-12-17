using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStone.Model.Parseables.FreeCompany.Members;
using NetStone.Model.Parseables.Search.FreeCompany;
using NetStoneMCP.Services;
using NetStoneMCP.Model;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class FreeCompanyTool(INetStoneService netStone, ILogger<FreeCompanyTool> logger)
    {
        private readonly INetStoneService _netStoneService = netStone;
        private readonly ILogger<FreeCompanyTool> _logger = logger;

        [McpServerTool(Name = "get_fc_information", Title = "Get Free Company information")]
        [Description("Get FFXIV Free Company (FC) summary information by company name and world/server.")]
        public async Task<FreeCompanySearchEntry?> GetFCInformation(
            [Description("The free company name.")] string name,
            [Description("The world / server name (e.g. 'Bahamut', 'Tonberry').")] string world,
            CancellationToken cancellationToken = default
        )
        {
            return await _netStoneService.GetFCInformation(name, world, cancellationToken);
        }

        [McpServerTool(Name = "get_fc_members", Title = "Get Free Company members")]
        [Description("Get members of an FFXIV Free Company (FC) by company name and world/server: name, character ID (for get_player_info), Grand Company rank and FC rank.")]
        public async Task<IEnumerable<FcMemberDto>?> GetFCMembers(
            [Description("The free company name.")] string name,
            [Description("The world / server name (e.g. 'Bahamut', 'Tonberry').")] string world,
            CancellationToken cancellationToken = default
        )
        {
            var freeCompany = await _netStoneService.GetFCInformation(name, world, cancellationToken);

            if (freeCompany is null) return null;

            if (string.IsNullOrEmpty(freeCompany.Id)) return null;

            // NetStone 每位成員帶頭像與兩個階級圖示網址，佔 8 成；512 人的部隊原樣回傳約 5.7 萬 token
            var members = await _netStoneService.GetFCMembers(freeCompany.Id, cancellationToken);
            return members?.Select(m => new FcMemberDto(m.Name, m.Id, m.Rank, m.FreeCompanyRank)).ToList();
        }
    }
}
