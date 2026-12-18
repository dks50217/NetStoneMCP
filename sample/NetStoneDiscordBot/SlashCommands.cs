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
        Command("housing", "空房", "Available housing plots on a world", "查詢伺服器目前的空地", World()),
        Command("character", "角色", "Job levels of a character", "查詢角色的各職業等級",
            Option("name", "名稱", "Full character name, e.g. Tataru Taru", "角色全名，例如 Tataru Taru", autocomplete: false),
            World()),  // 不填伺服器的跨服搜尋實測找不到存在的角色，先規定要填
        Command("collectable", "收藏", "How to get a mount, minion, emote and more", "坐騎、寵物、表情等怎麼取得",
            Category(),
            Option("name", "名稱", "English or Japanese name (type 2+ letters for suggestions)", "英文或日文名稱（輸入 2 個字以上會跳出建議）")),
        Command("maintenance", "維護", "Current and upcoming maintenance", "目前和即將進行的維護"),
        Command("arbitrage", "倒賣", "Buy on another world in your data center and resell at home", "在同資料中心的其他伺服器買、回自己的伺服器賣",
            Option("world", "伺服器", "Your home world, e.g. Bahamut", "你的伺服器，例如 Bahamut"), Item()),
    ];

    // 這些指令的伺服器欄位只能填單一 world，自動完成不列資料中心和地區
    public static bool WorldOnly(string command) => command is "housing" or "character" or "arbitrage";

    public static readonly (string Value, string Name, string ZhName)[] Categories =
    [
        ("mounts", "Mounts", "坐騎"), ("minions", "Minions", "寵物"), ("emotes", "Emotes", "情感動作"), ("hairstyles", "Hairstyles", "髮型"),
        ("orchestrions", "Orchestrion rolls", "樂譜"), ("spells", "Blue Mage spells", "青魔法"), ("bardings", "Chocobo bardings", "陸行鳥裝甲"),
        ("fashions", "Fashion accessories", "時尚配件"),
    ];

    public static (string Tool, Dictionary<string, object?> Args) ToToolCall(string command, IReadOnlyDictionary<string, string> o) => command switch
    {
        "craft" => ("get_craft_profit", new() { ["worldOrDataCenter"] = o["world"], ["item"] = o["item"] }),
        "price" => ("get_market_price", new() { ["worldOrDataCenter"] = o["world"], ["item"] = o["item"] }),
        "housing" => ("get_house_information", new() { ["world"] = o["world"] }),
        "character" => ("get_player_class_job", new() { ["name"] = o["name"], ["world"] = o.GetValueOrDefault("world") }),
        "collectable" => ("search_ffxiv_collectable", new() { ["category"] = o["category"], ["name"] = o["name"], ["limit"] = 6 }),
        "maintenance" => ("ffxiv_get_current_maintenance", new()),
        "arbitrage" => ("get_market_arbitrage", new() { ["homeWorld"] = o["world"], ["items"] = new[] { o["item"] }, ["top"] = 5 }),
        _ => throw new ArgumentException($"Unknown command {command}"),
    };

    public static string Format(string command, IReadOnlyDictionary<string, string> o, JsonElement data) => Truncate(command switch
    {
        "craft" => FormatCraft(data),
        "price" => FormatPrice(o["item"], data),
        "housing" => FormatHousing(o["world"], data),
        "character" => FormatCharacter(o, data),
        "collectable" => FormatCollectable(o["category"], data),
        "maintenance" => FormatMaintenance(data),
        "arbitrage" => FormatArbitrage(o["world"], data),
        _ => throw new ArgumentException($"Unknown command {command}"),
    });

    // 職業用玩家慣用的英文縮寫，依角色定位分組；工具只回傳已解鎖的職業
    private static readonly (string Group, (string Key, string Abbr)[] Jobs)[] JobGroups =
    [
        ("坦克", [("paladin", "PLD"), ("warrior", "WAR"), ("darkKnight", "DRK"), ("gunbreaker", "GNB")]),
        ("補師", [("whiteMage", "WHM"), ("scholar", "SCH"), ("astrologian", "AST"), ("sage", "SGE")]),
        ("近戰", [("monk", "MNK"), ("dragoon", "DRG"), ("ninja", "NIN"), ("samurai", "SAM"), ("reaper", "RPR"), ("viper", "VPR")]),
        ("遠程", [("bard", "BRD"), ("machinist", "MCH"), ("dancer", "DNC")]),
        ("法系", [("blackMage", "BLM"), ("summoner", "SMN"), ("redMage", "RDM"), ("pictomancer", "PCT"), ("blueMage", "BLU")]),
        ("生產", [("carpenter", "CRP"), ("blacksmith", "BSM"), ("armorer", "ARM"), ("goldsmith", "GSM"), ("leatherworker", "LTW"), ("weaver", "WVR"), ("alchemist", "ALC"), ("culinarian", "CUL")]),
        ("採集", [("miner", "MIN"), ("botanist", "BTN"), ("fisher", "FSH")]),
        ("其他", [("eureka", "優雷卡"), ("bozja", "博茲雅")]),
    ];

    private static string FormatCharacter(IReadOnlyDictionary<string, string> o, JsonElement d)
    {
        var world = o.GetValueOrDefault("world");
        var sb = new StringBuilder($"**{o["name"]}**{(string.IsNullOrEmpty(world) ? "" : $"（{world}）")}\n");
        var known = new HashSet<string>();
        foreach (var (group, jobs) in JobGroups)
        {
            var parts = jobs.Where(j => known.Add(j.Key) && Num(d, j.Key) is not null).Select(j => $"{j.Abbr} {Num(d, j.Key):0}").ToList();
            if (parts.Count > 0) sb.AppendLine($"{group}　{string.Join(" · ", parts)}");
        }
        // 新職業或新內容：不在表裡也照樣列出，不會漏掉
        var extra = d.ValueKind == JsonValueKind.Object
            ? d.EnumerateObject().Where(p => !known.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.Number).Select(p => $"{p.Name} {p.Value}").ToList()
            : [];
        if (extra.Count > 0) sb.AppendLine($"其他　{string.Join(" · ", extra)}");
        return sb.ToString();
    }

    // 用中文搜尋時有 nameZh（繁中名稱），優先顯示
    public static string CollectableName(JsonElement c) => Str(c, "nameZh") ?? Str(c, "name") ?? "";

    private static string FormatCollectable(string category, JsonElement d)
    {
        var results = d.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList() : [];
        if (results.Count == 0) return "找不到符合的項目。";

        var c = results[0];
        var zh = Categories.FirstOrDefault(x => x.Value == category).ZhName ?? category;
        var english = Str(c, "nameZh") is null ? "" : $"{Str(c, "name")}，";
        var sb = new StringBuilder($"**{CollectableName(c)}**（{english}{zh}{(Str(c, "patch") is { } patch ? $"，{patch} 版" : "")}）\n");
        if (c.TryGetProperty("sources", out var src) && src.ValueKind == JsonValueKind.Array && src.GetArrayLength() > 0)
            sb.AppendLine("取得方式：" + string.Join("；", src.EnumerateArray().Select(s => Str(s, "type") is { } t ? $"{Str(s, "text")}（{t}）" : Str(s, "text"))));
        var facts = new List<string>();
        if (Str(c, "owned") is { } owned) facts.Add($"擁有率 {owned}");
        if (c.TryGetProperty("tradeable", out var tr) && tr.ValueKind is JsonValueKind.True or JsonValueKind.False)
            facts.Add(tr.ValueKind == JsonValueKind.True ? "可交易" : "不可交易");
        if (facts.Count > 0) sb.AppendLine(string.Join(" · ", facts));
        if (Str(c, "description") is { Length: > 0 } desc) sb.AppendLine($"> {desc.ReplaceLineEndings(" ")}");

        var total = Num(d, "total") ?? results.Count;
        if (total > 1)
            sb.AppendLine($"另外 {total - 1:0} 個符合：{string.Join("、", results.Skip(1).Select(CollectableName))}{(total > results.Count ? "…" : "")}");
        return sb.ToString();
    }

    private static readonly (string Key, string Label)[] MaintenanceKinds =
        [("game", "遊戲"), ("lodestone", "Lodestone 官網"), ("mog", "商城"), ("companion", "手機 App"), ("psn", "PlayStation Network")];

    private static string FormatMaintenance(JsonElement d)
    {
        var sb = new StringBuilder();
        foreach (var (key, label) in MaintenanceKinds)
        {
            if (!d.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var m in list.EnumerateArray())
            {
                var now = m.TryGetProperty("current", out var cur) && cur.ValueKind == JsonValueKind.True ? "🔧 進行中　" : "";
                sb.AppendLine($"**{label}**　{now}{Str(m, "title")}");
                if (Time(m, "start") is { } start && Time(m, "end") is { } end)
                    sb.AppendLine($"<t:{start}:f> ～ <t:{end}:f>（<t:{end}:R>結束）");  // Discord 會換成每個人自己的當地時間
                if (Str(m, "url") is { Length: > 0 } url) sb.AppendLine($"<{url}>");
            }
        }
        return sb.Length == 0 ? "目前沒有已公告的維護。" : sb.ToString();
    }

    private static string FormatArbitrage(string home, JsonElement d)
    {
        var rows = Items(d).ValueKind == JsonValueKind.Array ? Items(d).EnumerateArray().ToList() : [];
        var sb = new StringBuilder();
        if (rows.Count == 0) sb.AppendLine($"目前在 {home} 的資料中心找不到有賺頭的倒賣機會。");
        foreach (var r in rows)
        {
            var hq = r.TryGetProperty("hq", out var h) && h.ValueKind == JsonValueKind.True ? " HQ" : "";
            sb.AppendLine($"**{Str(r, "name")}{hq}**：在 {Str(r, "buyWorld")} 買 {Gil(Num(r, "buyPrice"))} gil → 回 {home} 賣 {Gil(Num(r, "homeSellPrice"))} gil");
            sb.AppendLine($"　扣稅後每個賺 {Gil(Num(r, "profitPerUnit"))} gil · 可買 {Gil(Num(r, "profitableUnitsListed"))} 個 · {home} 每日成交約 {Gil(Num(r, "homeSalesPerDay"))} 個 · 預估每日賺 {Gil(Num(r, "expectedDailyProfit"))} gil");
        }
        AppendWarnings(sb, d);
        return sb.ToString();
    }

    private static long? Time(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t.ToUnixTimeSeconds() : null;

    // 查詢成功但沒有符合的結果時，工具回傳空內容
    public static string NotFound(string command) => command switch
    {
        "character" => "找不到這個角色，請確認名稱（要全名）和伺服器。",
        "price" or "craft" or "arbitrage" => "找不到這個物品的資料，請從下拉選單選擇物品名稱。",
        _ => "找不到符合的結果。",
    };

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

    private static SlashCommandOptionBuilder Option(string name, string zhName, string description, string zhDescription, bool autocomplete = true, bool required = true) => new SlashCommandOptionBuilder()
        .WithName(name).WithNameLocalizations(new Dictionary<string, string> { ["zh-TW"] = zhName })
        .WithDescription(description).WithDescriptionLocalizations(new Dictionary<string, string> { ["zh-TW"] = zhDescription })
        .WithType(ApplicationCommandOptionType.String).WithRequired(required).WithAutocomplete(autocomplete);

    private static SlashCommandOptionBuilder World(bool required = true) =>
        Option("world", "伺服器", "World, e.g. Tonberry", "伺服器，例如 Tonberry", required: required);

    // 分類用下拉選單（choices），不用自動完成
    private static SlashCommandOptionBuilder Category()
    {
        var option = Option("category", "分類", "Category", "分類", autocomplete: false);
        foreach (var (value, name, zhName) in Categories)
            option.AddChoice(name, value, new Dictionary<string, string> { ["zh-TW"] = zhName });
        return option;
    }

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
