using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NetStoneMCP.Model
{
    public class ItemInformationDto
    {
        public int ItemId { get; set; }

        /// <summary>
        /// Language code, e.g., "en", "ja", "de", "fr"
        /// </summary>
        public string Language { get; set; } = "en";

        public string? Name { get; set; }
    }

    /// <summary>物品名稱或 ID 解析結果</summary>
    public class ItemResolution
    {
        /// <summary>輸入字串 → 物品（輸入是數字 ID 時 Name 為 null）</summary>
        public Dictionary<string, ItemInformationDto> Resolved { get; } = new();
        /// <summary>找不到精確名稱的輸入 → 最多 5 個候選</summary>
        public Dictionary<string, List<ItemInformationDto>> Unresolved { get; } = new();
    }
}
