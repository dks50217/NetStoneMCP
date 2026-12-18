using System.Globalization;
using System.Text;
using System.Text.Json;
using Discord;

namespace NetStoneDiscordBot;

// 斜線指令：參數已經是結構化的，直接呼叫 MCP 工具再自己排版，不經過 OpenAI（不花 AI 費用）
public static class SlashCommands
{
    public const int DiscordLimit = 2000;
    private const int MaxListLines = 15;

    public static ApplicationCommandProperties[] Build() =>
    [
        Command("craft", "製作利潤", "Is crafting an item cheaper than buying it?", "自己做划算還是直接買？", Location(), Item()),
        Command("price", "市價", "Market prices of an item", "查詢物品的市場價格", Location(), Item()),
        Command("housing", "空房", "Available housing plots on a world", "查詢伺服器目前的空地",
            Option("world", "伺服器", "World, e.g. Tonberry", "伺服器，例如 Tonberry")),
    ];

    public static (string Tool, Dictionary<string, object?> Args) ToToolCall(string command, IReadOnlyDictionary<string, string> o) => command switch
    {
        "craft" => ("get_craft_profit", new() { ["worldOrDataCenter"] = o["world"], ["item"] = o["item"] }),
        "price" => ("get_market_price", new() { ["worldOrDataCenter"] = o["world"], ["item"] = o["item"] }),
        "housing" => ("get_house_information", new() { ["world"] = o["world"] }),
        _ => throw new ArgumentException($"Unknown command {command}"),
    };

    public static string Format(string command, IReadOnlyDictionary<string, string> o, JsonElement data) => Truncate(command switch
    {
        "craft" => FormatCraft(data),
        "price" => FormatPrice(o["item"], data),
        "housing" => FormatHousing(o["world"], data),
        _ => throw new ArgumentException($"Unknown command {command}"),
    });

    // 工具錯誤去掉 SDK 加的前綴，只留給人看的原因
    public static string ErrorText(string text) =>
        "⚠️ " + System.Text.RegularExpressions.Regex.Replace(text, @"^An error occurred invoking '[^']*':\s*", "");

    public static string Truncate(string text) => text.Length <= DiscordLimit ? text : text[..(DiscordLimit - 1)] + "…";

    private static string FormatCraft(JsonElement d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"**{Str(d, "name")}**（{Str(d, "scope")}，一次做 {Gil(Num(d, "amountResult") ?? 1)} 個）");
        sb.AppendLine($"售價 {Gil(Num(d, "sellPricePerUnit"))} gil／個 · 每日成交約 {Gil(Num(d, "salesPerDay"))} 個");
        sb.AppendLine($"製作成本 {Gil(Num(d, "craftCostPerUnit"))} gil／個");
        var profit = Num(d, "profitPerUnit");
        sb.AppendLine(profit is null
            ? "利潤：未知（缺少價格資料）"
            : $"利潤 {Gil(profit)} gil／個（{(Num(d, "profitMargin") * 100)?.ToString("0.#", CultureInfo.InvariantCulture) ?? "未知"}%）→ {(profit > 0 ? "✅ 自己做划算" : "❌ 直接買比較划算")}");

        if (d.TryGetProperty("materials", out var mats) && mats.ValueKind == JsonValueKind.Array)
        {
            sb.AppendLine("材料：");
            foreach (var m in mats.EnumerateArray())
            {
                var how = Str(m, "decision") switch
                {
                    "buy" => $"買 {Gil(Num(m, "buyUnitPrice"))} gil",
                    "craft" => $"自製 {Gil(Num(m, "craftUnitCost"))} gil",
                    _ => "沒有價格",
                };
                sb.AppendLine($"• {Str(m, "name")} ×{Gil(Num(m, "quantity"))}：{how}");
            }
        }
        AppendWarnings(sb, d);
        return sb.ToString();
    }

    private static string FormatPrice(string item, JsonElement d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"**{item}** 在 {Str(d, "worldName") ?? Str(d, "dcName") ?? Str(d, "regionName")}");
        sb.AppendLine($"最低價：NQ {Gil(Num(d, "minPriceNQ"))} · HQ {Gil(Num(d, "minPriceHQ"))}");
        sb.AppendLine($"平均成交：NQ {Gil(Num(d, "averagePriceNQ"))} · HQ {Gil(Num(d, "averagePriceHQ"))} · 每日約 {Gil(Num(d, "regularSaleVelocity"))} 個");
        if (d.TryGetProperty("listings", out var listings) && listings.ValueKind == JsonValueKind.Array && listings.GetArrayLength() > 0)
        {
            sb.AppendLine("最便宜的掛單：");
            foreach (var l in listings.EnumerateArray().Take(5))
            {
                var hq = l.TryGetProperty("hq", out var h) && h.ValueKind == JsonValueKind.True ? " HQ" : "";
                sb.AppendLine($"• {Gil(Num(l, "pricePerUnit"))} gil ×{Gil(Num(l, "quantity"))}{hq}（{Str(l, "worldName")}）");
            }
        }
        AppendWarnings(sb, d);
        return sb.ToString();
    }

    private static string FormatHousing(string world, JsonElement data)
    {
        var plots = Items(data).EnumerateArray().ToList();
        if (plots.Count == 0) return $"**{world}** 目前沒有空地。";

        var sb = new StringBuilder($"**{world}** 目前有 {plots.Count} 塊空地\n");
        foreach (var p in plots.Take(MaxListLines))
        {
            var lotto = Num(p, "lottoEntries") is double n ? $"（抽籤 {n:0} 人）" : "";
            sb.AppendLine($"• {Str(p, "district")} {Str(p, "area")}　{Str(p, "type")}・{Str(p, "size")}　{Str(p, "price")} gil{lotto}");
        }
        if (plots.Count > MaxListLines) sb.AppendLine($"…還有 {plots.Count - MaxListLines} 塊");
        return sb.ToString();
    }

    // 2025 版協定把陣列包在 {"result":[...]}，2026-07-28 版直接是陣列
    public static JsonElement Items(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("result", out var r) ? r : data;

    private static void AppendWarnings(StringBuilder sb, JsonElement d)
    {
        if (d.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array && w.GetArrayLength() > 0)
            sb.AppendLine("⚠️ 部分資料缺漏：" + string.Join("；", w.EnumerateArray().Select(x => x.ToString())));
    }

    private static double? Num(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Gil(double? v) =>
        v is null ? "未知" : v.Value.ToString("#,0.#", CultureInfo.InvariantCulture);

    private static SlashCommandOptionBuilder Option(string name, string zhName, string description, string zhDescription) => new SlashCommandOptionBuilder()
        .WithName(name).WithNameLocalizations(new Dictionary<string, string> { ["zh-TW"] = zhName })
        .WithDescription(description).WithDescriptionLocalizations(new Dictionary<string, string> { ["zh-TW"] = zhDescription })
        .WithType(ApplicationCommandOptionType.String).WithRequired(true).WithAutocomplete(true);

    private static SlashCommandOptionBuilder Location() =>
        Option("world", "伺服器", "World, data center or region, e.g. Gaia", "伺服器、資料中心或地區，例如 Gaia");

    private static SlashCommandOptionBuilder Item() =>
        Option("item", "物品", "Item name in English (type 2+ letters for suggestions)", "英文物品名稱（輸入 2 個字以上會跳出建議）");

    private static ApplicationCommandProperties Command(string name, string zhName, string description, string zhDescription, params SlashCommandOptionBuilder[] options) =>
        new SlashCommandBuilder()
            .WithName(name).WithNameLocalizations(new Dictionary<string, string> { ["zh-TW"] = zhName })
            .WithDescription(description).WithDescriptionLocalizations(new Dictionary<string, string> { ["zh-TW"] = zhDescription })
            .AddOptions(options)
            .Build();
}
