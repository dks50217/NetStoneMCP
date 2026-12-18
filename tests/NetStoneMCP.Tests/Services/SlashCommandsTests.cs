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
            CollectionAssert.AreEquivalent(new[] { "craft", "price", "housing" }, names);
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
