using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NetStoneMCP.Services;

namespace NetStoneMCP;

internal static class ToolInputLimits
{
    private const int Search = 256;

    // Keep discovery and enforcement in sync, including optional strings and array members.
    private static int MaxLength(string tool, string parameter) => parameter switch
    {
        "characterId" => 20,
        "world" or "dataCenter" or "homeWorld" or "worldOrDataCenter" or "memberName" => 64,
        "name" when tool is "get_player_info" or "get_player_class_job" or "get_character_mount_count" => 64,
        "name" when tool is "get_fc_information" or "get_fc_members" or "get_linkshell_information"
            or "get_crossworld_linkshell_information" => 128,
        "rank" or "freeCompanyRank" or "id" => 128,
        "patch" => 32,
        _ => Search
    };

    public static void ApplySchemas(McpServerOptions options)
    {
        if (options.ToolCollection == null) return;
        foreach (var serverTool in options.ToolCollection)
        {
            var tool = serverTool.ProtocolTool;
            var schema = JsonNode.Parse(tool.InputSchema.GetRawText())!;
            if (schema["properties"] is not JsonObject properties) continue;
            foreach (var (name, property) in properties)
            {
                var target = property?["items"] ?? property;
                if (target != null && IsString(target["type"]))
                    target["maxLength"] = MaxLength(tool.Name, name);
            }
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
    }

    private static bool IsString(JsonNode? type) => type is JsonArray types
        ? types.Any(t => (string?)t == "string")
        : (string?)type == "string";

    public static string? Validate(RequestContext<CallToolRequestParams> context)
    {
        if (context.Params?.Arguments is not { } arguments) return null;
        foreach (var (name, value) in arguments)
        {
            if (name == "items" && context.Params.Name == "get_market_arbitrage")
            {
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is < 1 or > UniversalisService.MaxItemsPerRequest)
                    return $"Provide 1 to {UniversalisService.MaxItemsPerRequest} items per call.";
                foreach (var item in value.EnumerateArray())
                    if (item.ValueKind != JsonValueKind.String || TooLong(item, Search))
                        return $"Each item must be a string of at most {Search} characters.";
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                var limit = MaxLength(context.Params.Name, name);
                if (TooLong(value, limit))
                {
                    // Only echo parameter names declared by the server.
                    var parameter = context.MatchedPrimitive is McpServerTool tool &&
                        tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties) &&
                        properties.TryGetProperty(name, out _) ? name : "this argument";
                    return $"Use at most {limit} characters for {parameter}.";
                }
            }
        }
        return null;
    }

    // JSON Schema lengths count Unicode code points, including supplementary CJK characters.
    private static bool TooLong(JsonElement value, int limit) =>
        value.GetString() is string text && text.Length > limit && text.EnumerateRunes().Count() > limit;
}
