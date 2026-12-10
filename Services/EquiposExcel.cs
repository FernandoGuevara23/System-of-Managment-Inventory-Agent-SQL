using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed partial class EquiposExcel(InventarioDbContext db, EquiposService equipment,
    ModelosTiposVisibilidadStore modelosTiposVisibilidad)
{
    public static readonly string[] Headers = ["Categoria", "DeviceType", "serviceTag", "payroll", "hostname", "IMEI", "brand", "model", "mac", "comments", "location", "accesorios", "MqAsset"];
    private static readonly HashSet<string> Missing = ["", "#N/A", "#N/A N/A", "#NA", "-1.#IND", "-1.#QNAN", "-NaN", "-nan", "1.#IND", "1.#QNAN", "<NA>", "N/A", "NA", "NULL", "NaN", "None", "n/a", "nan", "null"];
    private static string? Text(object? value) => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    private static string? UpperText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
    private static string Key(string value) => value.Trim().ToLowerInvariant().Replace(' ', '_');
    private static string TypeKey(string value) => string.Join(" ", value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    private static string MacKey(string value) => value.ToUpperInvariant().Replace(":", "").Replace("-", "").Replace(".", "").Replace(" ", "");
    public async Task<byte[]> ExportHistory()
    {
        var records = await db.Movimientos_Equipos.AsNoTracking()
            .OrderBy(x => x.Fecha).ThenBy(x => x.Id).ToListAsync();
        var values = new List<object?[]>();
        values.Add(new object?[] { "No.", "Fecha", "Usuario", "Módulo", "Service Tag", "Acción", "Detalle" });
        values.AddRange(records.Select(x => new object?[]
        {
            x.Id,
            x.Fecha.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            x.Usuario,
            ModulosHistorial.Etiqueta(x.Modulo),
            x.Service_Tag,
            x.Accion,
            x.Detalle
        }));

        using var output = new MemoryStream();
        output.Write(Template(false));
        output.Position = 0;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, true))
        {
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sheetData = new XElement(ns + "sheetData");
            for (var r = 0; r < values.Count; r++)
            {
                var row = new XElement(ns + "row", new XAttribute("r", r + 1));
                for (var c = 0; c < values[r].Length; c++)
                {
                    var value = values[r][c];
                    if (value == null) continue;
                    var cell = new XElement(ns + "c", new XAttribute("r", $"{(char)('A' + c)}{r + 1}"), new XAttribute("t", value is int ? "n" : "inlineStr"));
                    cell.Add(value is int
                        ? new XElement(ns + "v", Text(value))
                        : new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Text(value))));
                    row.Add(cell);
                }
                sheetData.Add(row);
            }
            var columns = new XElement(ns + "cols", Enumerable.Range(0, values[0].Length).Select(c =>
                new XElement(ns + "col", new XAttribute("min", c + 1), new XAttribute("max", c + 1),
                    new XAttribute("width", Math.Clamp(values.Max(row => Text(row[c])?.Length ?? 0) + 3, 14, 60)), new XAttribute("customWidth", 1))));
            var sheet = new XElement(ns + "worksheet", columns, sheetData);
            XDocument workbook;
            using (var input = zip.GetEntry("xl/workbook.xml")!.Open()) workbook = XDocument.Load(input);
            workbook.Descendants(ns + "sheet").Single().SetAttributeValue("name", "Historial General");
            void Replace(string path, XNode xml)
            {
                zip.GetEntry(path)!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(xml.ToString());
            }
            Replace("xl/workbook.xml", workbook);
            Replace("xl/worksheets/sheet1.xml", sheet);
        }
        return output.ToArray();
    }

    public static byte[] Template(bool includeInstructions = true)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            void Add(string path, XNode xml) { using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false)); writer.Write(xml.ToString()); }
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace package = "http://schemas.openxmlformats.org/package/2006/relationships";
            XNamespace content = "http://schemas.openxmlformats.org/package/2006/content-types";
            var types = new XElement(content + "Types",
                new XElement(content + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(content + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")));
            void Override(string path, string type) => types.Add(new XElement(content + "Override", new XAttribute("PartName", path), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml." + type + "+xml")));
            Override("/xl/workbook.xml", "sheet.main"); Override("/xl/styles.xml", "styles"); Override("/xl/worksheets/sheet1.xml", "worksheet");
            if (includeInstructions) Override("/xl/worksheets/sheet2.xml", "worksheet");
            Add("[Content_Types].xml", types);
            XElement Relationship(string id, string type, string target) => new(package + "Relationship", new XAttribute("Id", id), new XAttribute("Type", rel.NamespaceName + "/" + type), new XAttribute("Target", target));
            Add("_rels/.rels", new XElement(package + "Relationships", Relationship("rId1", "officeDocument", "xl/workbook.xml")));
            var sheets = new XElement(ns + "sheets", new XElement(ns + "sheet", new XAttribute("name", "Equipos"), new XAttribute("sheetId", 1), new XAttribute(rel + "id", "rId1")));
            var relationships = new XElement(package + "Relationships", Relationship("rId1", "worksheet", "worksheets/sheet1.xml"), Relationship("rIdStyles", "styles", "styles.xml"));
            if (includeInstructions)
            {
                sheets.Add(new XElement(ns + "sheet", new XAttribute("name", "Instrucciones"), new XAttribute("sheetId", 2), new XAttribute(rel + "id", "rId2")));
                relationships.Add(Relationship("rId2", "worksheet", "worksheets/sheet2.xml"));
            }
            Add("xl/workbook.xml", new XElement(ns + "workbook", new XAttribute(XNamespace.Xmlns + "r", rel), sheets));
            Add("xl/_rels/workbook.xml.rels", relationships);
            Add("xl/styles.xml", XElement.Parse("""
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Calibri"/></font></fonts>
                  <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF17694F"/><bgColor indexed="64"/></patternFill></fill></fills>
                  <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="49" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="49" fontId="1" fillId="2" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/></cellXfs>
                  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                </styleSheet>
                """));
            XElement Cell(string reference, string value, int style = 0) => new(ns + "c", new XAttribute("r", reference), new XAttribute("t", "inlineStr"), new XAttribute("s", style), new XElement(ns + "is", new XElement(ns + "t", value)));
            var sheet = new XElement(ns + "worksheet",
                new XElement(ns + "sheetViews", new XElement(ns + "sheetView", new XAttribute("workbookViewId", 0), new XElement(ns + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
                new XElement(ns + "cols", Headers.Select((h, i) => new XElement(ns + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", h is "comments" or "accesorios" ? 32 : 22), new XAttribute("customWidth", 1), new XAttribute("style", 1)))),
                new XElement(ns + "sheetData", new XElement(ns + "row", new XAttribute("r", 1), new XAttribute("ht", 24), new XAttribute("customHeight", 1), Headers.Select((h, i) => Cell($"{(char)('A' + i)}1", h, 2)))));
            if (includeInstructions) sheet.Add(new XElement(ns + "dataValidations", new XAttribute("count", 1),
                new XElement(ns + "dataValidation", new XAttribute("type", "list"), new XAttribute("allowBlank", 0),
                    new XAttribute("showErrorMessage", 1), new XAttribute("errorTitle", "Categoría no válida"),
                    new XAttribute("error", "Selecciona EQUIPMENT o CELLPHONE."), new XAttribute("sqref", "A2:A10001"),
                    new XElement(ns + "formula1", "\"EQUIPMENT,CELLPHONE\""))));
            Add("xl/worksheets/sheet1.xml", sheet);
            if (includeInstructions)
            {
                string[] instructions = [
                    "Carga de equipos y teléfonos",
                    "Captura los datos en la hoja Equipos desde la fila 2. No cambies los encabezados.",
                    "Obligatorios para todos: Categoria, DeviceType, serviceTag, brand y model.",
                    "Service Tag identifica el equipo en el inventario y es obligatorio también para teléfonos.",
                    "Categoria admite solamente EQUIPMENT (equipos) o CELLPHONE (teléfonos). No se deduce de otros campos.",
                    "DeviceType es el tipo del catálogo (por ejemplo Laptops o iPhone). Puede repetirse entre equipos; no es el hostname.",
                    "Los tipos nuevos se crean automáticamente al confirmar con la categoría indicada. No necesitan existir previamente en el catálogo.",
                    "En la vista previa puedes seleccionar un tipo del catálogo para todas las filas de un grupo; se aplicará su categoría sin modificar el catálogo.",
                    "Payroll es opcional; si se captura, debe pertenecer a un empleado existente. Se permiten empleados inactivos.",
                    "IMEI es opcional; se aceptan valores de más de 15 caracteres, hasta el límite de almacenamiento de 50 caracteres.",
                    "MqAsset es opcional; puedes dejar la celda vacía si el equipo no tiene ese identificador.",
                    "La vista previa muestra cada equipo con Service Tag, hostname, categoría, tipo, nombre del empleado y payroll antes de confirmar.",
                    "Con payroll válido el inventario muestra Asignado; sin payroll muestra Disponible. Estado conserva los valores internos Disponible/Inactivo/Reasignado y los equipos Inactivos se muestran como tales.",
                    "Hostname puede quedar vacío. Si se repite en el archivo, las filas repetidas se importan con hostname NULL y se muestra una advertencia; si ya existe en el inventario, la importación se bloquea. MAC se conserva como MAC.",
                    "Las columnas están en formato Texto. Conserva ese formato al pegar Service Tag y MAC para no perder ceros.",
                    "No repitas Service Tag dentro del archivo o respecto al inventario. Revisa las advertencias de hostname en la vista previa.",
                    "No incluyas filas de ejemplo ni filas vacías entre equipos. La importación indica la fila que debes corregir.",
                    "Revisa categorías, tipos nuevos y errores en la vista previa. Nada se guarda hasta confirmar y se valida de nuevo al guardar.",
                    "La plantilla registra el dispositivo. La asignación de línea se gestiona por separado."
                ];
                Add("xl/worksheets/sheet2.xml", new XElement(ns + "worksheet",
                    new XElement(ns + "cols", new XElement(ns + "col", new XAttribute("min", 1), new XAttribute("max", 1), new XAttribute("width", 130), new XAttribute("customWidth", 1))),
                    new XElement(ns + "sheetData", instructions.Select((text, i) => new XElement(ns + "row", new XAttribute("r", i + 1), Cell($"A{i + 1}", text, i == 0 ? 2 : 0))))));
            }
        }
        return output.ToArray();
    }
}
