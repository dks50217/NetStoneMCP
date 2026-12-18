using HtmlAgilityPack;
using NetStone;
using NetStone.Definitions;
using NetStone.Definitions.Model;
using NetStone.Definitions.Model.FreeCompany;
using NetStone.Model.Parseables.FreeCompany.Members;
using NetStone.Model.Parseables.Search.FreeCompany;

namespace NetStoneMCP.Tests.Helpers;

internal static class FreeCompanyFixture
{
    private static readonly DefinitionsPack LinkId = new() { Selector = "a", Attribute = "href", PerlBasedRegex = @"(\d+)" };

    public static FreeCompanySearchEntry Company() => new(null!,
        HtmlNode.CreateNode("<div><a href='/freecompany/42/'>Test FC</a></div>"),
        new FreeCompanySearchEntryDefinition { Id = LinkId });

    public static FreeCompanyMembers Page(int number, string html, int pages = 2)
    {
        var definition = new PagedDefinition<FreeCompanyMembersEntryDefinition>
        {
            Root = new() { Selector = "section" },
            PageInfo = new() { Selector = "p", PerlBasedRegex = @"(?<CurrentPage>\d+)/(?<NumPages>\d+)" },
            Entry = new()
            {
                Root = new() { Selector = "div" },
                Id = LinkId, Name = new() { Selector = "a" },
                Rank = new() { Selector = "i" }, FreeCompanyRank = new() { Selector = "b" }
            }
        };
        var root = HtmlNode.CreateNode($"<main><p>{number}/{pages}</p><section>{html}</section></main>");
        return new FreeCompanyMembers(LodestoneClient.GetCustomClient(null!), root, definition, "42");
    }
}
