using System.Net.Http;
using System.Text.Json;

namespace XbyFund.Data.Services;

/// <summary>
/// 股票代码 → 名称解析 + 校验（东方财富 suggest 公开接口）。
/// 输入接受 600519 / 600519.SH / sh600519；返回规范化 symbol（含 .SH/.SZ/.BJ）+ 名称。
/// 认 沪深A股（Classify=AStock）+ 北交所（Classify=NEEQ，QuoteID 前缀也是 0. 但属 .BJ）；
/// 北交所老代码（4xx/8xx）东财会迁移成新代码（920xxx），故无精确匹配时取首个股票结果（含迁移后代码）。
/// </summary>
public sealed class SymbolResolver
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public sealed record Resolved(bool Ok, string Symbol, string Name, string? Msg);

    private static string ExtractCode(string input)
    {
        var s = (input ?? "").Trim();
        var digits = new string(s.Where(char.IsDigit).ToArray());
        return digits;
    }

    public async Task<Resolved> ResolveAsync(string input)
    {
        var code = ExtractCode(input);
        if (code.Length != 6) return new(false, "", "", "代码需为 6 位数字");

        var url = $"https://searchapi.eastmoney.com/api/suggest/get?input={code}&type=14&token=D43BF722C8E33BDC906FB84D85E326E8&count=8";
        try
        {
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("QuotationCodeTable", out var t) ||
                !t.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array)
                return new(false, "", "", "未找到该代码");

            // 接受沪深A股(AStock)+北交所(NEEQ)；精确代码匹配优先，否则取首个股票结果
            // （北交所老代码 8xx/4xx 会被东财迁移成 920xxx，精确匹配失败时用迁移后代码）。
            string? bCode = null, bName = null, bClassify = null, bQuote = null;
            bool sawOther = false;
            foreach (var it in data.EnumerateArray())
            {
                var c = it.TryGetProperty("Code", out var cc) ? cc.GetString() : null;
                var classify = it.TryGetProperty("Classify", out var cl) ? cl.GetString() ?? "" : "";
                // 沪深A股=AStock、北交所=NEEQ；科创板(688/689)东财 Classify 返回数字(如"23")非"AStock"，
                // 故按代码前缀补认（科创板属沪市A股，QuoteID 前缀 1. -> .SH）。
                var isStar = (c ?? "").StartsWith("688") || (c ?? "").StartsWith("689");
                if (classify != "AStock" && classify != "NEEQ" && !isStar) { sawOther = true; continue; }
                var nm = (it.TryGetProperty("Name", out var nn) ? nn.GetString() : null) ?? "";
                var qid = it.TryGetProperty("QuoteID", out var q) ? q.GetString() ?? "" : "";
                if (c == code) { bCode = c; bName = nm; bClassify = classify; bQuote = qid; break; }  // 精确匹配
                if (bCode == null) { bCode = c; bName = nm; bClassify = classify; bQuote = qid; }      // 兜底首个股票
            }
            if (bCode == null)
                return new(false, "", "", sawOther ? "非 A 股标的" : "未找到匹配的 A 股代码");
            var suffix = bClassify == "NEEQ" ? "BJ"                       // 北交所(QuoteID 也是 0. 故必须先判 NEEQ)
                       : (bQuote ?? "").StartsWith("1.") ? "SH"
                       : (bQuote ?? "").StartsWith("0.") ? "SZ"
                       : SuffixByCode(bCode);
            return new(true, $"{bCode}.{suffix}", bName ?? "", null);
        }
        catch (Exception ex)
        {
            return new(false, "", "", "查询失败：" + ex.Message);
        }
    }

    /// <summary>无行情来源时的兜底定后缀：6→沪，4/8/9(920xxx)→北，其余→深。</summary>
    private static string SuffixByCode(string code) => code[0] switch
    {
        '6' => "SH",
        '4' or '8' or '9' => "BJ",
        _ => "SZ"
    };
}
