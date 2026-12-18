using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class CommonTool(ICommonService commonService, 
                            ILodeStoneNewsService lodeStoneNewsService, 
                            IThaliakService thaliakService, 
                            ICustomService customService,
                            ILogger<CommonTool> logger)
    {
        private readonly ICommonService _commonService = commonService;
        private readonly ILodeStoneNewsService _lodeStoneNewsService = lodeStoneNewsService;
        private readonly IThaliakService _thaliakService = thaliakService;
        private readonly ICustomService _customService = customService;
        private readonly ILogger<CommonTool> _logger = logger;

        [McpServerTool(Name = "get_data_center", Title = "Data centers",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List FFXIV data centers.")]
        public async Task<IEnumerable<DataCenterDto>?> GetDataCenter(CancellationToken cancellationToken = default)
        {
            return await _commonService.GetDataCenter(cancellationToken);
        }

        [McpServerTool(Name = "get_world", Title = "Worlds",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List worlds and their data centers to verify server names.")]
        public async Task<IEnumerable<WorldDto>?> GetWorlds(CancellationToken cancellationToken = default)
        {
            return await _commonService.GetWorlds(cancellationToken);
        }

        [McpServerTool(Name = "ffxiv_get_current_maintenance", Title = "Maintenance",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Check current and upcoming FFXIV maintenance times and details.")]
        public async Task<LodeStoneNewsMaintenance?> GetCurrentMaintenance(CancellationToken cancellationToken = default)
        {
            return await _lodeStoneNewsService.GetCurrentMaintenances(cancellationToken);
        }

        [McpServerTool(Name = "ffxiv_get_topics", Title = "Lodestone topics",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List recent Japanese Lodestone topics with post IDs.")]
        public async Task<IEnumerable<LodeStoneNewsItem>?> GetTopics(CancellationToken cancellationToken = default)
        {
            return await _lodeStoneNewsService.GetTopics(cancellationToken);
        }

        [McpServerTool(Name = "ffxiv_get_post", Title = "Lodestone post",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Read a Lodestone post by ID.")]
        public async Task<LodeStoneNewsItem?> GetPost(
            [Description("Post ID from ffxiv_get_topics.")] string id,
            CancellationToken cancellationToken = default)
        {
            return await _lodeStoneNewsService.GetPost(id, cancellationToken);
        }

        [McpServerTool(Name = "get_ffxiv_latest_versions", Title = "Game versions",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Check the latest FFXIV launcher, base game and expansion versions.")]
        public async Task<IEnumerable<LatestVersionDto>> GetLatestVersionsAsync(CancellationToken cancellationToken = default)
        {
            return await _thaliakService.GetLatestVersionsAsync(cancellationToken);
        }

        [McpServerTool(Name = "get_ffxiv_latest_chn_text_patch", Title = "Chinese text patch",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Get the latest community FFXIV Chinese text patch (漢化／中文化補丁) version and GitHub download link.")]
        public async Task<GithubReleaseDto?> GetFFXIVChnTextPatchLastReleaseAsync(CancellationToken cancellationToken = default)
        {
            return await _customService.GetGithubLastReleaseAsync(cancellationToken);
        }

        [McpServerTool(Name = "get_ffxiv_cht_lock_server", Title = "Character creation",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Check character creation availability by world on FFXIV Traditional Chinese servers (繁中服).")]
        public async Task<string?> GetFFXIVTraditionalChineseLockServerStatusAsync(CancellationToken cancellationToken = default)
        {
            return await _commonService.GetFFXIVTraditionalChineseLockServerStatus(cancellationToken);
        }
    }
}
