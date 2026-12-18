using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Discord;
using NetStoneDiscordBot;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services
{
    public class SlashCommandsTests
    {
        private static readonly Dictionary<string, string> Opts = new() { ["world"] = "Gaia", ["item"] = "Hi-Potion" };

        [Test]
        public void Build_ProducesValidCommands()
        {
            // Discord.Net 在 Build 時檢查名稱格式與長度；不合法會在這裡丟例外，而不是上線註冊時才失敗
            var names = SlashCommands.Build().Cast<SlashCommandProperties>().Select(c => c.Name.Value).ToList();
            CollectionAssert.AreEquivalent(new[] { "craft", "price", "housing", "character", "collectable", "maintenance", "arbitrage" }, names);
        }

        [Test]
        public void Format_Character_GroupsJobs_AndKeepsUnknownKeys()
        {
            var data = JsonDocument.Parse("""{"paladin":90,"warrior":100,"whiteMage":90,"carpenter":100,"eureka":22,"newJob":50}""").RootElement;

            var text = SlashCommands.Format("character", new Dictionary<string, string> { ["name"] = "Vigorous Thranduil", ["world"] = "Bahamut" }, data);

            StringAssert.StartsWith("**Vigorous Thranduil**（Bahamut）", text);
            StringAssert.Contains("坦克　PLD 90 · WAR 100", text);
            StringAssert.Contains("補師　WHM 90", text);
            StringAssert.Contains("生產　CRP 100", text);
            StringAssert.Contains("優雷卡 22", text);
            StringAssert.Contains("newJob 50", text);   // 新職業不在對照表裡也不能漏掉
            StringAssert.DoesNotContain("近戰", text);  // 沒解鎖的分組不顯示
        }

        [Test]
        public void Format_Collectable_ShowsSourcesAndOtherMatches()
        {
            // 形狀取自 search_ffxiv_collectable 的實際回傳
            var data = JsonDocument.Parse("""
                {"total":3,"results":[
                  {"name":"Fatter Cat","description":"Summon your fatter cat.","patch":"4.45","tradeable":false,"owned":"16.1%","sources":[{"type":"Premium","text":"Online Store"}]},
                  {"name":"Fat Cat"},{"name":"Cat Cart"}],"hasMore":false}
                """).RootElement;

            var text = SlashCommands.Format("collectable", new Dictionary<string, string> { ["category"] = "mounts", ["name"] = "cat" }, data);

            StringAssert.StartsWith("**Fatter Cat**（坐騎，4.45 版）", text);
            StringAssert.Contains("取得方式：Online Store（Premium）", text);
            StringAssert.Contains("擁有率 16.1% · 不可交易", text);
            StringAssert.Contains("另外 2 個符合：Fat Cat、Cat Cart", text);
        }

        [Test]
        public void Format_Collectable_PrefersChineseName()
        {
            var data = JsonDocument.Parse("""{"total":1,"results":[{"name":"Fatter Cat","nameZh":"貓大胖角笛","patch":"4.45"}]}""").RootElement;

            var text = SlashCommands.Format("collectable", new Dictionary<string, string> { ["category"] = "mounts", ["name"] = "貓大胖" }, data);

            StringAssert.StartsWith("**貓大胖角笛**（Fatter Cat，坐騎，4.45 版）", text);
        }

        [Test]
        public void Format_Maintenance_UsesDiscordTimestamps()
        {
            Assert.AreEqual("目前沒有已公告的維護。", SlashCommands.Format("maintenance", new Dictionary<string, string>(),
                JsonDocument.Parse("""{"companion":[],"game":[],"lodestone":[],"mog":[],"psn":[]}""").RootElement));

            var data = JsonDocument.Parse("""
                {"game":[{"title":"All Worlds Maintenance","url":"https://example.com/m","start":"2026-12-20T00:00:00Z","end":"2026-12-20T08:00:00Z","current":true}]}
                """).RootElement;

            var text = SlashCommands.Format("maintenance", new Dictionary<string, string>(), data);

            StringAssert.Contains("**遊戲**　🔧 進行中　All Worlds Maintenance", text);
            StringAssert.Contains("<t:1797724800:f> ～ <t:1797753600:f>", text);
        }

        [Test]
        public void Format_Arbitrage_ShowsRouteOrNothingFound()
        {
            var opts = new Dictionary<string, string> { ["world"] = "Bahamut", ["item"] = "Fire Shard" };
            var data = JsonDocument.Parse("""
                {"result":[{"name":"Fire Shard","hq":false,"buyWorld":"Ridill","buyPrice":40,"homeSellPrice":42,"profitPerUnit":0,"profitableUnitsListed":8000,"homeSalesPerDay":23322.5,"expectedDailyProfit":1027}],"warnings":[]}
                """).RootElement;

            StringAssert.Contains("**Fire Shard**：在 Ridill 買 40 gil → 回 Bahamut 賣 42 gil", SlashCommands.Format("arbitrage", opts, data));
            StringAssert.Contains("找不到有賺頭的倒賣機會", SlashCommands.Format("arbitrage", opts, JsonDocument.Parse("""{"result":[]}""").RootElement));
        }

        [Test]
        public void Format_Craft_ShowsVerdictAndMaterials()
        {
            // 形狀取自 get_craft_profit 的實際回傳
            var data = JsonDocument.Parse("""
                {"itemId":4552,"name":"Hi-Potion","scope":"Gaia","amountResult":3,"sellPricePerUnit":44,"salesPerDay":38.714287,
                 "craftCostPerUnit":111.7,"profitPerUnit":-67.7,"profitMargin":-1.538,
                 "materials":[{"name":"Distilled Water","quantity":1,"buyUnitPrice":5,"craftUnitCost":48,"decision":"buy"},
                              {"name":"Water Shard","quantity":2,"decision":"unpriced"}]}
                """).RootElement;

            var text = SlashCommands.Format("craft", Opts, data);

            StringAssert.Contains("**Hi-Potion**（Gaia，一次做 3 個）", text);
            StringAssert.Contains("利潤 -67.7 gil／個（-153.8%）→ ❌ 直接買比較划算", text);
            StringAssert.Contains("• Distilled Water ×1：買 5 gil", text);
            StringAssert.Contains("• Water Shard ×2：沒有價格", text);
        }

        [Test]
        public void Format_Craft_UnknownProfit_DoesNotGuess()
        {
            var data = JsonDocument.Parse("""{"name":"X","scope":"Gaia","isPartial":true,"warnings":["no sale price"]}""").RootElement;

            var text = SlashCommands.Format("craft", Opts, data);

            StringAssert.Contains("利潤：未知", text);
            StringAssert.Contains("⚠️ 部分資料缺漏：no sale price", text);
        }

        [Test]
        public void NotFound_HasCommandSpecificHint() =>
            StringAssert.Contains("角色", SlashCommands.NotFound("character"));

        [Test]
        public void ErrorText_StripsSdkPrefix() =>
            Assert.AreEqual("⚠️ 'Hi Potion': no item found.",
                SlashCommands.ErrorText("An error occurred invoking 'get_market_price': 'Hi Potion': no item found."));

        [TestCase("""{"result":[PLOTS]}""")]  // 2025 版協定
        [TestCase("""[PLOTS]""")]             // 2026-07-28 版協定
        public void Format_Housing_CapsListAndHandlesBothShapes(string shape)
        {
            var plot = """{"district":"海霧村 (Mist)","area":"1-36","type":"公會","size":"Medium","price":"20,000,000","lottoEntries":0}""";
            var data = JsonDocument.Parse(shape.Replace("PLOTS", string.Join(",", Enumerable.Repeat(plot, 20)))).RootElement;

            var text = SlashCommands.Format("housing", new Dictionary<string, string> { ["world"] = "Tonberry" }, data);

            StringAssert.StartsWith("**Tonberry** 目前有 20 塊空地", text);
            StringAssert.Contains("• 海霧村 (Mist) 1-36　公會・Medium　20,000,000 gil（抽籤 0 人）", text);
            StringAssert.Contains("…還有 5 塊", text);
            Assert.LessOrEqual(text.Length, SlashCommands.DiscordLimit);
        }
    }
}
