using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

namespace XbyFund.Data.Services;

/// <summary>
/// 零依赖的最小 XLSX 读取器（与 <see cref="XlsxWriter"/> 配对）：用内置 System.IO.Compression 解开
/// .xlsx（本质是 ZIP），再用 System.Xml.Linq 解析首个工作表，把每行还原为字符串单元格。
/// 关键：本系统导出用 inlineStr 内联文本，但用户在 Excel 中打开另存后 Excel 会改用「共享字符串表」
/// (xl/sharedStrings.xml, t="s")——两种都必须支持，否则读回来全是字符串索引数字。
/// 返回：List&lt;string[]&gt;，第 0 行为表头；空单元格补 ""；按列字母(A/B/…/AA)还原列位置。
/// </summary>
public static class XlsxReader
{
    /// <summary>解析 xlsx 字节，返回所有行（含表头行）。失败抛异常由上层捕获转友好错误。</summary>
    public static List<string[]> Read(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        var shared = ReadSharedStrings(zip);
        var sheet = FirstWorksheet(zip)
                    ?? throw new InvalidDataException("xlsx 内未找到工作表(xl/worksheets/*.xml)");

        using var s = sheet.Open();
        var doc = XDocument.Load(s);
        var rows = new List<string[]>();
        // 忽略命名空间，按 LocalName 取元素，稳健应对不同前缀
        var sheetData = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "sheetData");
        if (sheetData == null) return rows;

        foreach (var row in sheetData.Elements().Where(e => e.Name.LocalName == "row"))
        {
            var cells = new List<string>();
            int expectedCol = 0;
            foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
            {
                int col = ColIndex((string?)c.Attribute("r")) ?? expectedCol;
                while (cells.Count < col) cells.Add("");   // 补齐被跳过的空单元格
                cells.Add(CellText(c, shared));
                expectedCol = col + 1;
            }
            rows.Add(cells.ToArray());
        }
        return rows;
    }

    /// <summary>读取共享字符串表；无则返回空。每个 &lt;si&gt; 拼接其下所有 &lt;t&gt;(含 &lt;r&gt;&lt;t&gt; 富文本)。</summary>
    static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var e = zip.GetEntry("xl/sharedStrings.xml");
        if (e == null) return list;
        using var s = e.Open();
        var doc = XDocument.Load(s);
        foreach (var si in doc.Root!.Elements().Where(x => x.Name.LocalName == "si"))
        {
            var txt = string.Concat(si.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));
            list.Add(txt);
        }
        return list;
    }

    /// <summary>取首个工作表条目：优先 sheet1.xml，否则第一个 xl/worksheets/*.xml。</summary>
    static ZipArchiveEntry? FirstWorksheet(ZipArchive zip)
    {
        var ws = zip.Entries.Where(en =>
            en.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) &&
            en.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
        return ws.FirstOrDefault(en => en.FullName.EndsWith("sheet1.xml", StringComparison.OrdinalIgnoreCase))
               ?? ws.FirstOrDefault();
    }

    /// <summary>单元格取值：t="s" 查共享表；t="inlineStr" 取 &lt;is&gt;&lt;t&gt;；t="str" 取公式串；否则数字/其它取 &lt;v&gt;。</summary>
    static string CellText(XElement c, List<string> shared)
    {
        var t = (string?)c.Attribute("t");
        if (t == "inlineStr")
            return string.Concat(c.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));
        var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
        if (v == null) return "";
        if (t == "s" && int.TryParse(v, out var idx) && idx >= 0 && idx < shared.Count) return shared[idx];
        return v;   // number / str / boolean(0|1) 原样返回
    }

    /// <summary>单元格引用(如 "B12")取列号(0 基)：解析前导字母 A→0, B→1, …, AA→26。</summary>
    static int? ColIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        int col = 0, i = 0;
        foreach (var ch in cellRef)
        {
            if (ch >= 'A' && ch <= 'Z') { col = col * 26 + (ch - 'A' + 1); i++; }
            else break;
        }
        return i == 0 ? null : col - 1;
    }
}
