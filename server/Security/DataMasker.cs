using System.Text.Json;
using System.Text.Json.Nodes;

namespace XbyFund.Core.Security;

/// <summary>统一的持仓/信号/订单代码与名称脱敏器（当客户开启 mask_holdings 时覆盖全部可读接口）。</summary>
public static class DataMasker
{
    public static string MaskCode(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        var code = s.Split('.')[0];
        if (code.Length <= 2) return new string('*', code.Length);
        return code[0] + new string('*', code.Length - 2) + code[^1];
    }

    public static string MaskName(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        return s.Length == 1 ? "*" : s[..1] + new string('*', s.Length - 1);
    }

    public static List<Dictionary<string, object?>> MaskDynamicRows(IEnumerable<dynamic> rows)
    {
        var outp = new List<Dictionary<string, object?>>();
        foreach (var r in rows)
        {
            if (r is IDictionary<string, object> src)
            {
                var m = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in src) m[kv.Key] = kv.Value;
                MaskDictInPlace(m);
                outp.Add(m);
            }
            else if (r is not null)
            {
                string json = JsonSerializer.Serialize((object)r);
                JsonNode? node = JsonNode.Parse(json);
                MaskJsonNode(node);
                var dict = node is not null
                    ? JsonSerializer.Deserialize<Dictionary<string, object?>>(node.ToJsonString())
                    : null;
                outp.Add(dict ?? new Dictionary<string, object?>());
            }
        }
        return outp;
    }

    public static string MaskJsonString(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return "[]";
        try
        {
            var node = JsonNode.Parse(rawJson);
            MaskJsonNode(node);
            return node?.ToJsonString() ?? "[]";
        }
        catch
        {
            return "[]";
        }
    }

    public static object? MaskObject(object? obj)
    {
        if (obj is null) return null;
        var node = JsonSerializer.SerializeToNode(obj);
        MaskJsonNode(node);
        return node;
    }

    private static void MaskDictInPlace(Dictionary<string, object?> m)
    {
        foreach (var key in new[] { "symbol", "code", "Symbol", "Code" })
            if (m.TryGetValue(key, out var v) && v is not null)
                m[key] = MaskCode(v.ToString());
        foreach (var key in new[] { "name", "stock_name", "Name" })
            if (m.TryGetValue(key, out var v) && v is not null)
                m[key] = MaskName(v.ToString());
    }

    private static void MaskJsonNode(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(kv => kv.Key).ToList())
            {
                var val = obj[key];
                if (val is JsonValue jv && jv.TryGetValue<string>(out var str))
                {
                    if (key.Equals("symbol", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("code", StringComparison.OrdinalIgnoreCase))
                        obj[key] = MaskCode(str);
                    else if (key.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                             key.Equals("stock_name", StringComparison.OrdinalIgnoreCase))
                        obj[key] = MaskName(str);
                }
                else
                {
                    MaskJsonNode(val);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
                MaskJsonNode(item);
        }
    }
}
