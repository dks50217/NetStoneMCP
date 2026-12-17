using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NetStoneMCP.Model
{
    public class CraftProfitDto
    {
        public int ItemId { get; set; }
        public string Name { get; set; } = "";
        public string Scope { get; set; } = "";
        /// <summary>一次製作產出的數量</summary>
        public int AmountResult { get; set; }

        /// <summary>預估售價：市場目前最低 HQ 掛單，沒有則用 HQ 成交均價，再沒有則用 NQ</summary>
        public double? SellPricePerUnit { get; set; }
        public double AverageSoldPriceHQ { get; set; }
        public double AverageSoldPriceNQ { get; set; }
        public double SalesPerDay { get; set; }

        /// <summary>每個素材取「直接買」與「自己做」較便宜者後的單位成本</summary>
        public double? CraftCostPerUnit { get; set; }
        public double? ProfitPerUnit { get; set; }
        /// <summary>利潤 / 售價，0.25 = 25%</summary>
        public double? ProfitMargin { get; set; }

        /// <summary>做一次（產出 AmountResult 個）需要的素材樹</summary>
        public List<CraftNodeDto> Materials { get; set; } = new();
        public bool IsPartial => Warnings.Count > 0;
        public List<string> Warnings { get; set; } = new();
        public List<string> UnpricedItems { get; set; } = new();
        /// <summary>配方查詢失敗的素材只能以市價計算，成本可能偏高。</summary>
        public List<string> FailedRecipeLookups { get; set; } = new();
    }

    public class CraftNodeDto
    {
        public int ItemId { get; set; }
        public string? Name { get; set; }
        /// <summary>做一次上層物品所需數量</summary>
        public int Quantity { get; set; }
        /// <summary>市場最低單價（NQ/HQ 取低者），null = 查不到</summary>
        public int? BuyUnitPrice { get; set; }
        /// <summary>自己製作的單位成本，null = 沒有配方或已達展開深度</summary>
        public double? CraftUnitCost { get; set; }
        /// <summary>buy / craft / unpriced</summary>
        public string Decision { get; set; } = "buy";
        public double? TotalCost { get; set; }
        /// <summary>自己製作時的配方產量</summary>
        public int AmountResult { get; set; } = 1;
        public List<CraftNodeDto> Materials { get; set; } = new();
        /// <summary>配方查詢失敗；不輸出，彙整到 CraftProfitDto.FailedRecipeLookups</summary>
        [JsonIgnore] public bool RecipeLookupFailed { get; set; }
    }
}
