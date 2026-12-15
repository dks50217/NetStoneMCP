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
}
