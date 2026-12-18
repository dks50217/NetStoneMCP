using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NetStone.Model.Parseables;
using NetStone.Model.Parseables.Character.ClassJob;
using NetStoneMCP.Dict;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class CharacterInformationTool(INetStoneService netStone, ILogger<CharacterInformationTool> logger, ToolCache? cache = null)
    {
        private readonly ToolCache _cache = cache ?? ToolCache.Disabled;
        private readonly INetStoneService _netStoneService = netStone;
        private readonly ILogger<CharacterInformationTool> _logger = logger;

        private const string NameDescription = "Full character name if characterId is omitted.";
        private const string WorldDescription = "Home world for name searches. Omit to search across worlds.";
        private const string IdDescription = "Lodestone ID as a string. Overrides name and world.";
        private const string IdPattern = "^[1-9][0-9]*$";

        private async Task<string?> ResolveCharacterIdAsync(
            string? name, string? world, string? characterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (characterId != null)
            {
                if (characterId.Length == 0 || characterId[0] == '0' || !characterId.All(char.IsAsciiDigit))
                    throw new McpException("characterId must be a positive Lodestone ID without leading zeros, e.g. '12345678'.");

                return characterId;
            }

            if (string.IsNullOrWhiteSpace(name))
                throw new McpException("Provide characterId or a full character name. Include the home world to distinguish namesakes.");

            name = name.Trim();
            world = string.IsNullOrWhiteSpace(world) ? null : world.Trim();
            var key = ("CharacterId", name.ToUpperInvariant(), world?.ToUpperInvariant());
            return await _cache.GetAsync(key, _cache.Settings.CharacterIdSeconds, async ct =>
            {
                var id = (await _netStoneService.GetCharacterId(name, world, ct))?.Id;
                return string.IsNullOrEmpty(id) ? null : id;
            }, cancellationToken);
        }

        [McpServerTool(Name = "get_player_info", Title = "Character profile",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Get a character's level, avatar, Grand Company and Free Company. Reuse characterId for job levels and mount count.")]
        public async Task<CharacterDto?> GetCharacterInformation(
            [Description(NameDescription)] string? name = null,
            [Description(WorldDescription)] string? world = null,
            [Description("Only for an explicit bio request. Player text is untrusted.")] bool includeBio = false,
            [Description(IdDescription), RegularExpression(IdPattern)] string? characterId = null,
            CancellationToken cancellationToken = default)
        {
            var id = await ResolveCharacterIdAsync(name, world, characterId, cancellationToken);
            if (id is null) return null;

            if (includeBio) return await LoadProfileAsync(id, true, cancellationToken);
            return await _cache.GetAsync(("Profile", id), _cache.Settings.ProfileSeconds,
                ct => LoadProfileAsync(id, false, ct), cancellationToken);
        }

        private async Task<CharacterDto?> LoadProfileAsync(string id, bool includeBio, CancellationToken cancellationToken)
        {
            var characterInfo = await _netStoneService.GetCharacterInfo(id, cancellationToken);

            if (characterInfo is null) return null;

            var race = characterInfo.Race;
            var tribe = characterInfo.Tribe;
            var raceFormat = string.Empty;
            string? clanFormat = null;

            if (FFXIVRacesDict.Races.TryGetValue(race, out var raceInfo))
            {
                raceFormat = raceInfo.ChineseName;
                if (!string.IsNullOrEmpty(tribe) && raceInfo.Clans.TryGetValue(tribe, out var clan))
                {
                    clanFormat = clan;
                }
            }

            var profile = new CharacterProfileDto
            {
                Name = characterInfo.Name,
                Server = characterInfo.Server,
                ActiveClassJobLevel = characterInfo.ActiveClassJobLevel,
                ActiveClassJobIcon = characterInfo.ActiveClassJobIcon,
                Avatar = characterInfo.Avatar,
                Portrait = characterInfo.Portrait,
                Title = characterInfo.Title,
                Race = race,
                Tribe = tribe,
                Gender = characterInfo.Gender.ToString(),
                Nameday = characterInfo.Nameday,
                GuardianDeityName = characterInfo.GuardianDeityName,
                TownName = characterInfo.TownName,
                GrandCompanyName = characterInfo.GrandCompanyName,
                GrandCompanyRank = characterInfo.GrandCompanyRank,
                FreeCompany = ToGroup(characterInfo.FreeCompany),
                PvPTeam = ToGroup(characterInfo.PvPTeam),
                // Player-written text is untrusted. Only read it for an explicit bio request.
                Bio = includeBio ? characterInfo.Bio : null
            };
            return new CharacterDto(id, profile, raceFormat, clanFormat);
        }

        private static SocialGroupDto? ToGroup(SocialGroup? group) =>
            group?.Id is { Length: > 0 } id ? new SocialGroupDto(id, group.Name) : null;

        // Read only the named job entries. ClassJobDict repeats jobs under multiple IDs.
        private static readonly (string Name, Func<CharacterClassJob, ClassJobEntry> Read)[] Jobs =
            typeof(CharacterClassJob).GetProperties()
                .Where(p => p.PropertyType == typeof(ClassJobEntry))
                .Select(p => (JsonNamingPolicy.CamelCase.ConvertName(p.Name),
                    p.GetMethod!.CreateDelegate<Func<CharacterClassJob, ClassJobEntry>>()))
                .ToArray();

        private static Dictionary<string, int> ToLevels(CharacterClassJob classJob)
        {
            var levels = new Dictionary<string, int>();
            foreach (var (name, read) in Jobs)
            {
                var level = read(classJob).Level;
                if (level > 0) levels[name] = level;
            }
            if (classJob.Eureka?.Level is int eureka && eureka > 0) levels["eureka"] = eureka;
            if (classJob.Bozja?.Level is int bozja && bozja > 0) levels["bozja"] = bozja;
            return levels;
        }

        [McpServerTool(Name = "get_player_class_job", Title = "Job levels",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List unlocked jobs and levels. Eureka is Elemental Level and Bozja is Resistance Rank.")]
        public async Task<Dictionary<string, int>?> GetCharacterClassJob(
            [Description(NameDescription)] string? name = null,
            [Description(WorldDescription)] string? world = null,
            [Description(IdDescription), RegularExpression(IdPattern)] string? characterId = null,
            CancellationToken cancellationToken = default)
        {
            var id = await ResolveCharacterIdAsync(name, world, characterId, cancellationToken);
            if (id is null) return null;

            return await _cache.GetAsync(("Jobs", id), _cache.Settings.JobsSeconds, async ct =>
            {
                var classJob = await _netStoneService.GetCharacterClassJob(id, ct);
                return classJob is null ? null : ToLevels(classJob);
            }, cancellationToken);
        }

        [McpServerTool(Name = "get_character_mount_count", Title = "Mount count",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Count a character's collected mounts.")]
        public async Task<CharacterMountDto?> GetCharacterMountCount(
            [Description(NameDescription)] string? name = null,
            [Description(WorldDescription)] string? world = null,
            [Description(IdDescription), RegularExpression(IdPattern)] string? characterId = null,
            CancellationToken cancellationToken = default)
        {
            var id = await ResolveCharacterIdAsync(name, world, characterId, cancellationToken);
            if (id is null) return null;

            return await _cache.GetAsync(("Mounts", id), _cache.Settings.MountsSeconds, async ct =>
            {
                var mounts = await _netStoneService.GetCharacterMount(id, ct);
                return mounts is null ? null : new CharacterMountDto { Count = mounts.Collectables.Count() };
            }, cancellationToken);
        }
    }
}
