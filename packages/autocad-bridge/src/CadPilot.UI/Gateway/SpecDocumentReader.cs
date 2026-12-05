using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CadPilot.UI.Gateway
{
    /// <summary>
    /// 工程上游文档解析器：直接读取 OpenXML 格式的设计计算说明书（.docx）、参数电子表格（.xlsx）及文本表格，提取结构化工程设计参数。
    /// </summary>
    public static class SpecDocumentReader
    {
        public static string ExtractSpecificationText(string filePath, int maxChars = 16000)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return string.Empty;

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string raw;
            if (ext == ".docx")
                raw = ReadDocx(filePath);
            else if (ext == ".xlsx")
                raw = ReadXlsx(filePath);
            else
                raw = File.ReadAllText(filePath, Encoding.UTF8);

            if (raw.Length > maxChars)
                raw = raw.Substring(0, maxChars) + "\n...[已截断超出上限段落]";
            return raw;
        }

        private static string ReadDocx(string path)
        {
            StringBuilder sb = new StringBuilder();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry docEntry = zip.GetEntry("word/document.xml");
                if (docEntry == null) return string.Empty;

                XDocument xdoc;
                using (Stream s = docEntry.Open())
                {
                    xdoc = XDocument.Load(s);
                }

                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                XElement body = xdoc.Root != null ? xdoc.Root.Element(w + "body") : null;
                if (body == null) return string.Empty;

                foreach (XElement node in body.Elements())
                {
                    if (node.Name == w + "p")
                    {
                        string para = ExtractParagraphText(node, w);
                        if (!string.IsNullOrWhiteSpace(para))
                            sb.AppendLine(para.Trim());
                    }
                    else if (node.Name == w + "tbl")
                    {
                        sb.AppendLine();
                        foreach (XElement row in node.Elements(w + "tr"))
                        {
                            List<string> cells = new List<string>();
                            foreach (XElement cell in row.Elements(w + "tc"))
                            {
                                List<string> cellParas = new List<string>();
                                foreach (XElement cp in cell.Elements(w + "p"))
                                {
                                    string t = ExtractParagraphText(cp, w).Trim();
                                    if (!string.IsNullOrEmpty(t)) cellParas.Add(t);
                                }
                                cells.Add(string.Join(" ", cellParas.ToArray()));
                            }
                            if (cells.Count > 0)
                                sb.AppendLine("| " + string.Join(" | ", cells.ToArray()) + " |");
                        }
                        sb.AppendLine();
                    }
                }
            }
            return sb.ToString();
        }

        private static string ExtractParagraphText(XElement p, XNamespace w)
        {
            StringBuilder sb = new StringBuilder();
            foreach (XElement t in p.Descendants(w + "t"))
                sb.Append(t.Value);
            return sb.ToString();
        }

        private static string ReadXlsx(string path)
        {
            StringBuilder sb = new StringBuilder();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                List<string> sharedStrings = new List<string>();
                ZipArchiveEntry sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

                if (sharedEntry != null)
                {
                    using (Stream s = sharedEntry.Open())
                    {
                        XDocument sx = XDocument.Load(s);
                        if (sx.Root != null)
                        {
                            foreach (XElement si in sx.Root.Elements(ns + "si"))
                            {
                                StringBuilder itemSb = new StringBuilder();
                                foreach (XElement t in si.Descendants(ns + "t"))
                                    itemSb.Append(t.Value);
                                sharedStrings.Add(itemSb.ToString());
                            }
                        }
                    }
                }

                int sheetIndex = 1;
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (!entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) ||
                        !entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                        continue;

                    sb.AppendLine(string.Format("[Sheet {0}]", sheetIndex++));
                    using (Stream s = entry.Open())
                    {
                        XDocument wx = XDocument.Load(s);
                        if (wx.Root == null) continue;
                        foreach (XElement row in wx.Root.Descendants(ns + "row"))
                        {
                            List<string> vals = new List<string>();
                            foreach (XElement c in row.Elements(ns + "c"))
                            {
                                XAttribute tAttr = c.Attribute("t");
                                XElement vEl = c.Element(ns + "v");
                                string val = vEl != null ? vEl.Value : "";
                                if (tAttr != null && tAttr.Value == "s")
                                {
                                    int sIdx;
                                    if (int.TryParse(val, out sIdx) && sIdx >= 0 && sIdx < sharedStrings.Count)
                                        val = sharedStrings[sIdx];
                                }
                                if (!string.IsNullOrEmpty(val))
                                    vals.Add(val);
                            }
                            if (vals.Count > 0)
                                sb.AppendLine("| " + string.Join(" | ", vals.ToArray()) + " |");
                        }
                    }
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        public static List<string> ExtractKeyMetricsSummary(string content)
        {
            List<string> hits = new List<string>();
            if (string.IsNullOrEmpty(content)) return hits;

            Regex rx = new Regex(@"([^\r\n|]{2,18}[:：=]\s*[-+]?\d+(?:\.\d+)?\s*(?:mm|m|MPa|kPa|℃|°C|块|层|级|kW|kg/h|m3/h|DN\d+)?)", RegexOptions.IgnoreCase);
            MatchCollection mc = rx.Matches(content);
            for (int i = 0; i < mc.Count && hits.Count < 35; i++)
            {
                string item = mc[i].Value.Trim();
                if (!hits.Contains(item))
                    hits.Add(item);
            }
            return hits;
        }
    }
}
