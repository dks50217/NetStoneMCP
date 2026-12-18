using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class HouseTool(IPaissaHouseService paissaHouseService, 
                           ICommonService commonService,
                           ILogger<HouseTool> logger)
    {
        private readonly ICommonService _commonService = commonService;
        private readonly IPaissaHouseService _paissaHouseService = paissaHouseService;
        private readonly ILogger<HouseTool> _logger = logger;

        [McpServerTool(Name = "get_house_information", Title = "Housing plots",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find available housing plots (空地) and lottery entries by world. Resolves the world internally.")]
        public async Task<IEnumerable<PaissaHouseDto>?> GetHouseInformation(
            [Description("World name, e.g. Tonberry. An unambiguous prefix of at least 3 characters also works.")] string world,
            [Description("Data center, e.g. Elemental.")] string? dataCenter = null,
            CancellationToken cancellationToken = default
        )
        {
            if (string.IsNullOrWhiteSpace(world))
                throw new ModelContextProtocol.McpException("Provide a world name, e.g. Tonberry.");
            world = world.Trim();
            dataCenter = dataCenter?.Trim();
            var worlds = (await _commonService.GetWorlds(cancellationToken))?.ToList();

            if (worlds is null) return null;

            var worldItem = worlds.FirstOrDefault(w =>
                string.Equals(w.name, world, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(dataCenter) || string.Equals(w.datacenter_name, dataCenter, StringComparison.OrdinalIgnoreCase)));

            // Fallback in case an LLM swapped world and dataCenter
            if (worldItem is null && !string.IsNullOrWhiteSpace(dataCenter))
            {
                worldItem = worlds.FirstOrDefault(w =>
                    string.Equals(w.name, dataCenter, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(w.datacenter_name, world, StringComparison.OrdinalIgnoreCase));
            }

            if (worldItem is null && world.Length >= 3)
            {
                var matches = worlds.Where(w => w.name.StartsWith(world, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(dataCenter) || string.Equals(w.datacenter_name, dataCenter, StringComparison.OrdinalIgnoreCase)))
                    .Take(5).ToList();
                if (matches.Count > 1)
                    throw new ModelContextProtocol.McpException($"Ambiguous world. Specify the full name. Candidates include {string.Join(", ", matches.Select(w => w.name))}.");
                worldItem = matches.SingleOrDefault();
            }
            if (worldItem is null) throw new ModelContextProtocol.McpException("Unknown world or data center. Use get_world to check the names.");

            return await _paissaHouseService.GetHouseList(worldItem.id, cancellationToken);
        }
    }
}
