using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NetStoneMCP.Model
{
    public class PaissaHouseDto
    {
        public string? District { get; set; }
        public required string Area { get; set; }
        public required string Type { get; set; }
        public required string Size { get; set; }
        public required string Price { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] // 每筆都帶時間戳佔輸出 1/3，找空地用不到
        public DateTimeOffset LastUpdateTime { get; set; } // 不能是 required：JsonIgnore + required 會讓工具 schema 產生失敗，server 起不來
        public int? LottoEntries { get; set; }
        public int? LottoPhase { get; set; }
    }

    public class PaissaHouseModel
    {
        public int id { get; set; }
        public string? name { get; set; }
        public List<District>? districts { get; set; }
    }

    public class District
    {
        public int id { get; set; }
        public string? name { get; set; }
        public int num_open_plots { get; set; }
        public double oldest_plot_time { get; set; }
        public List<OpenPlot>? open_plots { get; set; }
    }

    public class OpenPlot
    {
        public int world_id { get; set; }
        public int district_id { get; set; }
        public int ward_number { get; set; }
        public int plot_number { get; set; }
        public int size { get; set; }
        public int price { get; set; }
        public double last_updated_time { get; set; }
        public double first_seen_time { get; set; }
        public double est_time_open_min { get; set; }
        public double est_time_open_max { get; set; }
        public int purchase_system { get; set; }
        public int? lotto_entries { get; set; }
        public int? lotto_phase { get; set; }
        public int? lotto_phase_until { get; set; }
    }
}
