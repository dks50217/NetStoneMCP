using NetStone.Model.Parseables.Character;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NetStoneMCP.Model
{
    public class CharacterDto
    {
        public required string CharacterId { get; set; }
        // LodestoneCharacter 轉成 JSON 物件，才能依需求拿掉 Bio（原物件的屬性是唯讀的）
        public System.Text.Json.Nodes.JsonObject? Character { get; set; }
        public required string Race { get; set; }
        public string? Clan { get; set; }
    }
}
