using NetStone.Model.Parseables.FreeCompany.Members;
using NetStone.Model.Parseables.Search.Character;
using NetStone.Model.Parseables.Search.FreeCompany;
using NetStone.Search.Character;
using NetStone.Search.FreeCompany;
using NetStone;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NetStone.Model.Parseables.Character.ClassJob;
using NetStone.Model.Parseables.Character;
using NetStone.Model.Parseables.CWLS;
using System.Xml.Linq;
using NetStone.Search.Linkshell;
using NetStone.Model.Parseables.Search.CWLS;
using NetStone.Model.Parseables.Search.Linkshell;
using NetStone.Model.Parseables.Linkshell;
using NetStone.Model.Parseables.Character.Collectable;

namespace NetStoneMCP.Services
{
    public interface INetStoneService
    {
        Task<LodestoneCharacter?> GetCharacterInfo(string id, CancellationToken cancellationToken = default);
        Task<FreeCompanySearchEntry?> GetFCInformation(string name, string world, CancellationToken cancellationToken = default);
        Task<CharacterClassJob?> GetCharacterClassJob(string id, CancellationToken cancellationToken = default);
        Task<CharacterSearchEntry?> GetCharacterId(string name, string? world, CancellationToken cancellationToken = default);
        Task<IEnumerable<FreeCompanyMembersEntry>?> GetFCMembers(string id, CancellationToken cancellationToken = default);
        Task<CrossworldLinkshellSearchEntry?> GetCrossworldLinkshellId(string name, string world, CancellationToken cancellationToken = default);
        Task<LodestoneCrossworldLinkshell?> GetCrossworldLinkshell(string id, CancellationToken cancellationToken = default);
        Task<LinkshellSearchEntry?> GetLinkshellId(string name, string world, CancellationToken cancellationToken = default);
        Task<LodestoneLinkshell?> GetLinkshell(string id, CancellationToken cancellationToken = default);
        Task<CharacterCollectable?> GetCharacterMount(string id, CancellationToken cancellationToken = default);
    }

    public class NetStoneService(Func<Task<LodestoneClient>>? factory = null) : INetStoneService
    {
        private readonly object _gate = new();
        private Task<LodestoneClient>? _initialization;

        // One shared attempt. A cancelled caller stops waiting without cancelling other callers.
        private Task<LodestoneClient> GetClientAsync()
        {
            lock (_gate)
            {
                if (_initialization is null || _initialization.IsFaulted || _initialization.IsCanceled)
                    _initialization = factory?.Invoke() ?? LodestoneClient.GetClientAsync();

                return _initialization;
            }
        }

        private async Task<T> QueryAsync<T>(Func<LodestoneClient, Task<T>> query, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var client = await GetClientAsync().WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                // NetStone 1.4.1 does not expose cancellation tokens for these operations.
                return await query(client).WaitAsync(ct);
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, ct))
            {
                throw new UpstreamException("Lodestone", ex);
            }
        }

        public async Task<CharacterSearchEntry?> GetCharacterId(string name, string? world, CancellationToken cancellationToken = default)
        {
            var searchResponse = await QueryAsync(client => client.SearchCharacter(new CharacterSearchQuery()
            {
                CharacterName = name,
                World = world ?? string.Empty
            }), cancellationToken);

            var lodestoneCharacter =
                searchResponse?.Results
                .FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));

            return lodestoneCharacter;
        }

        public async Task<LodestoneCharacter?> GetCharacterInfo(string id, CancellationToken cancellationToken = default)
        {
            var character = await QueryAsync(client => client.GetCharacter(id), cancellationToken);

            return character;
        }

        public async Task<FreeCompanySearchEntry?> GetFCInformation(string name, string world, CancellationToken cancellationToken = default)
        {
            var searchResponse = await QueryAsync(client => client.SearchFreeCompany(new FreeCompanySearchQuery()
            {
                Name = name,
                World = world
            }), cancellationToken);

            var freeCompany = searchResponse?.Results.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));

            return freeCompany;
        }

        public async Task<IEnumerable<FreeCompanyMembersEntry>?> GetFCMembers(string id, CancellationToken cancellationToken = default)
        {
            var searchResponse = await QueryAsync(client => client.GetFreeCompanyMembers(id: id), cancellationToken);

            var freeCompanyMembers = searchResponse?.Members;

            return freeCompanyMembers;
        }

        public async Task<CharacterClassJob?> GetCharacterClassJob(string id, CancellationToken cancellationToken = default)
        {
            var classJobResponse = await QueryAsync(client => client.GetCharacterClassJob(id: id), cancellationToken);

            return classJobResponse;
        }

        public async Task<CrossworldLinkshellSearchEntry?> GetCrossworldLinkshellId(string name, string world, CancellationToken cancellationToken = default)
        {
            var searchResponse = await QueryAsync(client => client.SearchCrossworldLinkshell(new CrossworldLinkshellSearchQuery()
            {
               DataCenter = world,
               Name = name
            }), cancellationToken);

            var crossworldLinkshell =
               searchResponse?.Results
               .FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));

            return crossworldLinkshell;
        }

        public async Task<LodestoneCrossworldLinkshell?> GetCrossworldLinkshell(string id, CancellationToken cancellationToken = default)
        {
            var result = await QueryAsync(client => client.GetCrossworldLinkshell(id: id), cancellationToken);

            return result;
        }

        public async Task<LinkshellSearchEntry?> GetLinkshellId(string name, string world, CancellationToken cancellationToken = default)
        {
            var searchResponse = await QueryAsync(client => client.SearchLinkshell(new LinkshellSearchQuery()
            {
                DataCenter = world,
                Name = name
            }), cancellationToken);

            var linkshell =
               searchResponse?.Results
               .FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));

            return linkshell;
        }

        public async Task<LodestoneLinkshell?> GetLinkshell(string id, CancellationToken cancellationToken = default)
        {
            var result = await QueryAsync(client => client.GetLinkshell(id: id), cancellationToken);

            return result;
        }

        public async Task<CharacterCollectable?> GetCharacterMount(string id, CancellationToken cancellationToken = default)
        {
            var result = await QueryAsync(client => client.GetCharacterMount(id), cancellationToken);

            return result;
        }
    }
}
