using System.IO;
using System.IO.Compression;
using System.Text;

namespace XbyFund.Data.Services;

/// <summary>
/// 零依赖的最小 XLSX 生成器：用内置 System.IO.Compression 把 Office Open XML
/// 各部件打进 ZIP，产出真正的 .xlsx（Excel 原生打开、无“格式与扩展名不符”警告、中文不乱码）。
/// 单元格：string -> inlineStr 文本；double/int/long/bool 数字 -> 数值单元格。bool 在上层转 是/否 字符串。
/// </summary>
public static class XlsxWriter
{
    /// <summary>把表头 + 数据行生成为 .xlsx 字节。cell 允许 string / double / int / long / null。</summary>
    public static byte[] Build(string sheetName, IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        var sheetXml = BuildSheetXml(headers, rows);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(zip, "[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "</Types>");

            AddEntry(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>");

            AddEntry(zip, "xl/workbook.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                "<sheets><sheet name=\"" + XmlEsc(sheetName) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
                "</workbook>");

            AddEntry(zip, "xl/_rels/workbook.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                "</Relationships>");

            AddEntry(zip, "xl/worksheets/sheet1.xml", sheetXml);
        }
        return ms.ToArray();
    }

    static string BuildSheetXml(IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
          .Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        int r = 1;
        AppendRow(sb, r++, headers.Cast<object?>().ToArray());
        foreach (var row in rows) AppendRow(sb, r++, row);
        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    static void AppendRow(StringBuilder sb, int rowIdx, object?[] cells)
    {
        sb.Append("<row r=\"").Append(rowIdx).Append("\">");
        for (int c = 0; c < cells.Length; c++)
        {
            var reference = ColRef(c) + rowIdx;
            var v = cells[c];
            if (v is null)
            {
                // 空单元格：省略即可
            }
            else if (v is double or float or int or long or decimal)
            {
                sb.Append("<c r=\"").Append(reference).Append("\"><v>")
                  .Append(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture))
                  .Append("</v></c>");
            }
            else
            {
                sb.Append("<c r=\"").Append(reference).Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                  .Append(XmlEsc(v.ToString() ?? "")).Append("</t></is></c>");
            }
        }
        sb.Append("</row>");
    }

    /// <summary>0 基列号 -> A, B, ..., Z, AA, AB ...</summary>
    static string ColRef(int idx)
    {
        var sb = new StringBuilder();
        idx++;
        while (idx > 0)
        {
            int rem = (idx - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            idx = (idx - 1) / 26;
        }
        return sb.ToString();
    }

    static string XmlEsc(string s) => s
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&apos;");

    static void AddEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(content);
    }
}
