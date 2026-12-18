using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NetStoneMCP.Model
{
    // The store's pagination metadata is input only. Advertise just the fields clients receive.
    public sealed record StoreProductResult(IReadOnlyList<StoreProduct> Products, bool HasMore);

    public class StoreProductDto
    {
        public List<StoreProduct>? products { get; set; }

        // API 的 meta.nextOffset 不是 null 就代表還有更多商品沒列出
        // getter 不公開：反序列化讀得到，輸出時不會出現
        public StoreProductMeta? meta { private get; set; }
        public bool hasMore => meta?.nextOffset != null;
    }

    public class StoreProductMeta
    {
        public int? nextOffset { get; set; }
    }

    public class StoreProduct
    {
        public string Name { get; set; } = string.Empty;
        public string PriceText { get; set; } = string.Empty;
        public string? SalePriceText { get; set; }
        public List<StoreProductItem>? items { get; set; }
    }

    public class StoreProductItem
    {
        public string? name { get; set; }
        public int number { get; set; }
    }
}
