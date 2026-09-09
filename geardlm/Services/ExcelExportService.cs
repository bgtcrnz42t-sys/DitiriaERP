using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Nexus.Services
{
    /// <summary>
    /// Minimal, dependency-free XLSX writer (produces a real .xlsx that Excel opens).
    /// </summary>
    public static class ExcelExportService
    {
        public static string CreateTempPath(string baseName)
            => Path.Combine(Path.GetTempPath(),
                $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");

        /// <summary>Writes a DataTable to a real .xlsx file.</summary>
        public static void Export(string filePath, DataTable table, string sheetName = "Sheet1")
        {
            var headers = new List<string>();
            foreach (DataColumn col in table.Columns)
                headers.Add(col.ColumnName);

            var rows = new List<IReadOnlyList<object>>();
            foreach (DataRow row in table.Rows)
            {
                var values = new object[table.Columns.Count];
                for (int i = 0; i < table.Columns.Count; i++)
                    values[i] = row[i];
                rows.Add(values);
            }

            Export(filePath, headers, rows, sheetName);
        }

        /// <summary>Writes headers + rows to a real .xlsx file.</summary>
        public static void Export(string filePath, IReadOnlyList<string> headers,
            IEnumerable<IReadOnlyList<object>> rows, string sheetName = "Sheet1")
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path is required.", nameof(filePath));

            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "[Content_Types].xml",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" +
                    """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">""" +
                    """<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>""" +
                    """<Default Extension="xml" ContentType="application/xml"/>""" +
                    """<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>""" +
                    """<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""" +
                    """</Types>""");

                WriteEntry(archive, "_rels/.rels",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" +
                    """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""" +
                    """<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>""" +
                    """</Relationships>""");

                WriteEntry(archive, "xl/workbook.xml",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" +
                    """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">""" +
                    $"<sheets><sheet name=\"{Escape(sheetName)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
                    """</workbook>""");

                WriteEntry(archive, "xl/_rels/workbook.xml.rels",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" +
                    """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""" +
                    """<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>""" +
                    """</Relationships>""");

                WriteEntry(archive, "xl/worksheets/sheet1.xml", BuildSheet(headers, rows));
            }
        }

        /// <summary>Opens the file with the default application (Excel).</summary>
        public static void OpenFile(string filePath)
        {
            if (!File.Exists(filePath)) return;
            Process.Start(new ProcessStartInfo { FileName = filePath, UseShellExecute = true });
        }

        private static void WriteEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        private static string BuildSheet(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object>> rows)
        {
            var sb = new StringBuilder();
            sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
            sb.Append("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
            sb.Append("<sheetData>");

            int rowIndex = 1;
            sb.Append($"<row r=\"{rowIndex}\">");
            for (int c = 0; c < headers.Count; c++)
            {
                string cellRef = CellRef(c);
                sb.Append($"<c r=\"{cellRef}{rowIndex}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(headers[c])}</t></is></c>");
            }
            sb.Append("</row>");
            rowIndex++;

            foreach (var row in rows)
            {
                sb.Append($"<row r=\"{rowIndex}\">");
                if (row != null)
                {
                    for (int c = 0; c < row.Count; c++)
                    {
                        string cellRef = CellRef(c);
                        sb.Append(WriteCell(cellRef, rowIndex, row[c]));
                    }
                }
                sb.Append("</row>");
                rowIndex++;
            }

            sb.Append("</sheetData></worksheet>");
            return sb.ToString();
        }

        private static string WriteCell(string cellRef, int rowIndex, object value)
        {
            if (value == null || value == DBNull.Value)
                return $"<c r=\"{cellRef}{rowIndex}\"/>";

            if (IsNumeric(value))
            {
                string num = Convert.ToDecimal(value, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture);
                return $"<c r=\"{cellRef}{rowIndex}\"><v>{num}</v></c>";
            }

            if (value is DateTime dt)
                return $"<c r=\"{cellRef}{rowIndex}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(dt.ToString("dd/MM/yyyy"))}</t></is></c>";

            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return $"<c r=\"{cellRef}{rowIndex}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(text)}</t></is></c>";
        }

        private static bool IsNumeric(object value) =>
            value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

        private static string CellRef(int columnIndex)
        {
            string letters = "";
            int n = columnIndex + 1;
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                letters = (char)('A' + rem) + letters;
                n = (n - 1) / 26;
            }
            return letters;
        }

        private static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'' : sb.Append("&apos;"); break;
                    default:
                        if (ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r')
                            sb.Append(' ');
                        else
                            sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}