using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace TRG2._0_VNET.Services;

public static class ReportesLineasExcel
{
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private sealed record CellValue(object Value, int Style = 0, string? Formula = null);

    public static byte[] Create(ReportesService.LineCalculation calculation)
    {
        List<CellValue[]> summary = [
            [new("Reporte con líneas activas", 3), new("", 3), new("", 3), new("", 3), new("", 3)],
            [new("CC", 1), new("HC (líneas)", 1), new("Monto total", 1)]
        ];
        List<CellValue[]> detail = [[new("CC", 1), new("Cuenta", 1), new("Número de teléfono", 1), new("Empleado", 1), new("Monto", 1)]];
        foreach (var line in calculation.Lines)
            detail.Add([new(ReportesService.CenterLabel(line.CC, line.Inactive)), new(line.Account), new(line.Phone), new(line.Employee), new(line.Amount, 2)]);

        var lastDetailRow = calculation.Lines.Length + 1;
        var activeCenters = calculation.Centers.Where(center => !center.Inactive && center.CC.HasValue).ToArray();
        foreach (var center in activeCenters)
        {
            var row = summary.Count + 1;
            var centers = $"'Detalle de líneas'!$A$2:$A${lastDetailRow}";
            var amounts = $"'Detalle de líneas'!$E$2:$E${lastDetailRow}";
            summary.Add([
                new(ReportesService.CenterLabel(center.CC)),
                new(center.HC, Formula: $"COUNTIF({centers},A{row})"),
                new(center.Total, 2, $"SUMIF({centers},A{row},{amounts})")
            ]);
        }
        var lastActiveCenterRow = summary.Count;
        var activeHC = activeCenters.Sum(center => center.HC);
        var activeTotal = activeCenters.Sum(center => center.Total);
        summary.Add([new("TOTAL GENERAL", 3),
            new(activeHC, 3, activeCenters.Length == 0 ? "0" : $"SUM(B3:B{lastActiveCenterRow})"),
            new(activeTotal, 4, activeCenters.Length == 0 ? "0" : $"SUM(C3:C{lastActiveCenterRow})")]);
        summary.Add([new("Reporte de todas las líneas (CC, Sin CC y Suspendidas)", 3), new("", 3), new("", 3), new("", 3), new("", 3)]);
        summary.Add([new("CC", 1), new("Cuenta", 1), new("Número de teléfono", 1), new("Empleado", 1), new("Monto", 1)]);
        foreach (var line in calculation.Lines)
            summary.Add([new(ReportesService.CenterLabel(line.CC, line.Inactive)), new(line.Account), new(line.Phone), new(line.Employee), new(line.Amount, 2)]);
        summary.Add([new($"TOTAL GENERAL ({calculation.HC} líneas)", 3), new("", 3), new("", 3), new("", 3), new(calculation.Total, 4,
            calculation.Lines.Length == 0 ? "0" : $"SUM(E{summary.Count + 1 - calculation.Lines.Length}:E{summary.Count})")]);
        detail.Add([new($"TOTAL GENERAL ({calculation.HC} líneas)", 3), new("", 3), new("", 3), new("", 3),
            new(calculation.Total, 4, calculation.Lines.Length == 0 ? "0" : $"SUM(E2:E{lastDetailRow})")]);


        using var output = new MemoryStream();
        output.Write(EquiposExcel.Template(false)); output.Position = 0;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, true))
        {
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace package = "http://schemas.openxmlformats.org/package/2006/relationships";
            XNamespace content = "http://schemas.openxmlformats.org/package/2006/content-types";
            XDocument Read(string path) { using var stream = zip.GetEntry(path)!.Open(); return XDocument.Load(stream); }
            void Write(string path, XNode xml)
            {
                zip.GetEntry(path)?.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(xml.ToString());
            }
            var workbook = Read("xl/workbook.xml");
            workbook.Descendants(Ns + "sheet").Single().SetAttributeValue("name", "Resumen por CC");
            workbook.Root!.Element(Ns + "sheets")!.Add(new XElement(Ns + "sheet",
                new XAttribute("name", "Detalle de líneas"), new XAttribute("sheetId", 2), new XAttribute(rel + "id", "rId2")));
            workbook.Root.Add(new XElement(Ns + "calcPr", new XAttribute("calcMode", "auto"),
                new XAttribute("fullCalcOnLoad", 1), new XAttribute("forceFullCalc", 1)));
            var relationships = Read("xl/_rels/workbook.xml.rels");
            relationships.Root!.Add(new XElement(package + "Relationship", new XAttribute("Id", "rId2"),
                new XAttribute("Type", rel.NamespaceName + "/worksheet"), new XAttribute("Target", "worksheets/sheet2.xml")));
            var types = Read("[Content_Types].xml");
            types.Root!.Add(new XElement(content + "Override", new XAttribute("PartName", "/xl/worksheets/sheet2.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
            Write("xl/workbook.xml", workbook);
            Write("xl/_rels/workbook.xml.rels", relationships);
            Write("[Content_Types].xml", types);
            Write("xl/styles.xml", Styles());
            Write("xl/worksheets/sheet1.xml", Sheet(summary, [28, 22, 24, 40, 22], autoFilter: false));
            Write("xl/worksheets/sheet2.xml", Sheet(detail, [18, 22, 24, 42, 22], landscape: true));
        }
        return output.ToArray();
    }

    private static XElement Sheet(List<CellValue[]> rows, int[] widths, bool landscape = false, bool autoFilter = true)
    {
        var lastColumn = (char)('A' + widths.Length - 1);
        var data = new XElement(Ns + "sheetData");
        for (var i = 0; i < rows.Count; i++)
        {
            var row = new XElement(Ns + "row", new XAttribute("r", i + 1));
            if (i == 0) { row.SetAttributeValue("ht", 30); row.SetAttributeValue("customHeight", 1); }
            for (var c = 0; c < rows[i].Length; c++)
            {
                var value = rows[i][c];
                var cell = new XElement(Ns + "c", new XAttribute("r", $"{(char)('A' + c)}{i + 1}"), new XAttribute("s", value.Style));
                var text = Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? "";
                if (value.Formula != null || value.Value is int or decimal)
                {
                    cell.SetAttributeValue("t", "n");
                    if (value.Formula != null) cell.Add(new XElement(Ns + "f", value.Formula));
         
                    cell.Add(new XElement(Ns + "v", text));
                }
                else
                {
  
                    cell.SetAttributeValue("t", "inlineStr");
                    cell.Add(new XElement(Ns + "is", new XElement(Ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
                }
                row.Add(cell);
            }
            data.Add(row);
        }
        var sheet = new XElement(Ns + "worksheet",
            new XElement(Ns + "sheetPr", new XElement(Ns + "pageSetUpPr", new XAttribute("fitToPage", 1))),
            new XElement(Ns + "dimension", new XAttribute("ref", $"A1:{lastColumn}{rows.Count}")),
            new XElement(Ns + "sheetViews", new XElement(Ns + "sheetView", new XAttribute("workbookViewId", 0), new XAttribute("showGridLines", 0),
                new XElement(Ns + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
            new XElement(Ns + "cols", widths.Select((width, i) => new XElement(Ns + "col", new XAttribute("min", i + 1),
                new XAttribute("max", i + 1), new XAttribute("width", width), new XAttribute("customWidth", 1)))), data);
        if (autoFilter && rows.Count > 2) sheet.Add(new XElement(Ns + "autoFilter", new XAttribute("ref", $"A1:{lastColumn}{rows.Count - 1}")));
        sheet.Add(new XElement(Ns + "pageMargins", new XAttribute("left", .35m), new XAttribute("right", .35m), new XAttribute("top", .5m),
            new XAttribute("bottom", .5m), new XAttribute("header", .2m), new XAttribute("footer", .2m)),
            new XElement(Ns + "pageSetup", new XAttribute("paperSize", 1), new XAttribute("orientation", landscape ? "landscape" : "portrait"),
                new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)));
        return sheet;
    }

    private static XElement Styles() => XElement.Parse("""
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <numFmts count="1"><numFmt numFmtId="164" formatCode="&quot;$&quot; #,##0.00"/></numFmts>
          <fonts count="3">
            <font><sz val="11"/><color rgb="FF172B40"/><name val="Calibri"/></font>
            <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
            <font><b/><sz val="11"/><color rgb="FF17694F"/><name val="Calibri"/></font>
          </fonts>
          <fills count="4">
            <fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF17694F"/><bgColor indexed="64"/></patternFill></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFE8F5EE"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="5">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
            <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
            <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
            <xf numFmtId="0" fontId="2" fillId="3" borderId="0" xfId="0" applyFont="1" applyFill="1"/>
            <xf numFmtId="164" fontId="2" fillId="3" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/>
          </cellXfs>
          <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
        </styleSheet>
        """);
}
