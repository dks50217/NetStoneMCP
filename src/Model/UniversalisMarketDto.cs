using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NetStoneMCP.Model
{
    // 只取需要的欄位；Universalis 其餘欄位直接忽略
    // ponytail: 不回傳 currentAveragePrice，會被惡搞高價掛單拉歪，用 minPrice + 成交均價
    public class UniversalisMarketDto
    {
        [JsonPropertyName("itemID")] public int ItemId { get; set; }
        [JsonPropertyName("worldName")] public string? WorldName { get; set; }
        [JsonPropertyName("dcName")] public string? DcName { get; set; }
        [JsonPropertyName("regionName")] public string? RegionName { get; set; }

        [JsonPropertyName("lastUploadTime")] public long LastUploadTimeMs { get; set; }
        public DateTimeOffset LastUpdated => DateTimeOffset.FromUnixTimeMilliseconds(LastUploadTimeMs);

        [JsonPropertyName("minPriceNQ")] public int MinPriceNQ { get; set; }
        [JsonPropertyName("minPriceHQ")] public int MinPriceHQ { get; set; }

        /// <summary>近期成交均價（非掛單均價）</summary>
        [JsonPropertyName("averagePriceNQ")] public double AverageSoldPriceNQ { get; set; }
        [JsonPropertyName("averagePriceHQ")] public double AverageSoldPriceHQ { get; set; }

        /// <summary>每日平均成交筆數</summary>
        [JsonPropertyName("regularSaleVelocity")] public double SalesPerDay { get; set; }

        [JsonPropertyName("listings")] public List<UniversalisListing> CheapestListings { get; set; } = new();
        [JsonPropertyName("recentHistory")] public List<UniversalisSale> RecentSales { get; set; } = new();
    }

    public class UniversalisListing
    {
        [JsonPropertyName("pricePerUnit")] public int PricePerUnit { get; set; }
        [JsonPropertyName("quantity")] public int Quantity { get; set; }
        [JsonPropertyName("hq")] public bool Hq { get; set; }
        [JsonPropertyName("worldName")] public string? WorldName { get; set; }
        [JsonPropertyName("retainerName")] public string? RetainerName { get; set; }
    }

    public class UniversalisSale
    {
        [JsonPropertyName("pricePerUnit")] public int PricePerUnit { get; set; }
        [JsonPropertyName("quantity")] public int Quantity { get; set; }
        [JsonPropertyName("hq")] public bool Hq { get; set; }
        [JsonPropertyName("worldName")] public string? WorldName { get; set; }
        [JsonPropertyName("timestamp")] public long TimestampSec { get; set; }
        public DateTimeOffset SoldAt => DateTimeOffset.FromUnixTimeSeconds(TimestampSec);
    }

    public class UniversalisMultiMarketDto
    {
        [JsonRequired, JsonPropertyName("items")] public Dictionary<string, UniversalisMarketDto> Items { get; set; } = new();
    }

    public class UniversalisDataCenter
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("worlds")] public List<int> Worlds { get; set; } = new();
    }

    public class UniversalisWorld
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
    }

    // /aggregated 端點：每個欄位分 world / dc / region 三種範圍，沒資料的範圍不會出現
    public class UniversalisAggregatedDto
    {
        [JsonRequired, JsonPropertyName("results")] public List<UniversalisAggregatedItem> Results { get; set; } = new();
    }

    public class UniversalisAggregatedItem
    {
        [JsonPropertyName("itemId")] public int ItemId { get; set; }
        [JsonPropertyName("nq")] public UniversalisAggregatedQuality? Nq { get; set; }
        [JsonPropertyName("hq")] public UniversalisAggregatedQuality? Hq { get; set; }
    }

    public class UniversalisAggregatedQuality
    {
        [JsonPropertyName("minListing")] public UniversalisScoped<UniversalisAggregatedPrice>? MinListing { get; set; }
        [JsonPropertyName("recentPurchase")] public UniversalisScoped<UniversalisAggregatedPrice>? RecentPurchase { get; set; }
        [JsonPropertyName("averageSalePrice")] public UniversalisScoped<UniversalisAggregatedPrice>? AverageSalePrice { get; set; }
        [JsonPropertyName("dailySaleVelocity")] public UniversalisScoped<UniversalisAggregatedQuantity>? DailySaleVelocity { get; set; }
    }

    public class UniversalisScoped<T>
    {
        [JsonPropertyName("world")] public T? World { get; set; }
        [JsonPropertyName("dc")] public T? Dc { get; set; }
        [JsonPropertyName("region")] public T? Region { get; set; }
    }

    public class UniversalisAggregatedPrice
    {
        [JsonPropertyName("price")] public double Price { get; set; }
        [JsonPropertyName("worldId")] public int? WorldId { get; set; }
    }

    public class UniversalisAggregatedQuantity
    {
        [JsonPropertyName("quantity")] public double Quantity { get; set; }
    }

    // Preserve the SDK's structured "result" array while reporting missing comparisons.
    public sealed record MarketArbitrageResult(List<MarketArbitrageDto> Result, List<int> MissingItemIds)
    {
        public bool IsPartial => MissingItemIds.Count > 0;
        public string[] Warnings => IsPartial
            ? ["Some items lack home prices or data center listings. Results cover only the remaining items."]
            : [];
    }

    public class MarketArbitrageDto
    {
        public int ItemId { get; set; }
        public string? Name { get; set; }
        public bool Hq { get; set; }
        /// <summary>資料中心內最低掛單所在的伺服器</summary>
        public string BuyWorld { get; set; } = "";
        public double BuyPrice { get; set; }
        /// <summary>自己伺服器的成交均價（沒有則用最近成交價）</summary>
        public double HomeSellPrice { get; set; }
        /// <summary>最便宜那筆扣 5% 出售稅後的每個利潤</summary>
        public double ProfitPerUnit { get; set; }
        /// <summary>資料中心掛單中買了還有賺的總數量（只看最便宜的 20 筆掛單）</summary>
        public int ProfitableUnitsListed { get; set; }
        /// <summary>自己伺服器每日成交量，太低代表賣不掉</summary>
        public double HomeSalesPerDay { get; set; }
        /// <summary>從便宜掛單一路買、一天最多賣出「每日成交量」個的利潤，排序依據</summary>
        public double ExpectedDailyProfit { get; set; }
    }
}
