using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExcelDataReader;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Models;
namespace TRG2._0_VNET.Services;

public sealed class LineasExcel(InventarioDbContext db, LineasService lines, EquiposService equipment, IDataProtectionProvider protection)
{
    public const long MaxFileBytes = 20 * 1024 * 1024;
    private const int MaxRows = 10000;
    private static readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase) { "", "#N/A", "#N/A N/A", "#NA", "<NA>", "N/A", "NA", "NULL", "NaN", "None" };
    private readonly IDataProtector protector = protection.CreateProtector("Inventario.LineasExcel.Confirmacion.v1");
    public sealed record Fila(int fila, string account, string telefono, decimal? total_archivo, decimal? total_anterior,
        decimal? total_nuevo, string accion, string? service_tag, string? empleado, int? payroll, string detalle, string[] avisos);
    public sealed record Resumen(int nuevas, int actualizaciones, int sin_cambios, int conflictos);
    public sealed record OrigenExcel(string hoja, int hojas_omitidas, int filas_resumen_omitidas);
    public sealed record Resultado(bool success, string message, Resumen resumen, Fila[] filas, string? confirmacion,
        bool puede_confirmar, bool confirmado, int procesadas, OrigenExcel origen);
    private sealed record Confirmation(string Identity, string Fingerprint, DateTimeOffset Expires);
    private sealed record Device(string ServiceTag, int? Payroll, string? Employee, string State, string? Hostname);
    private sealed record TablaExcel(Fila[] Rows, OrigenExcel Source);
    private sealed record Plan(Fila[] Rows, string Fingerprint, Dictionary<string, Telefono> Existing, Dictionary<string, Device> Devices, OrigenExcel Source);

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    private static string Header(object? value) => new(Text(value).Normalize(NormalizationForm.FormKD).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static string AccountKey(string? value) => (value ?? "").Trim().ToUpperInvariant();
    private static string PhoneKey(string? value) => new((value ?? "").Where(c => c >= '0' && c <= '9').ToArray());
    private static bool Empty(object? value) => value == null || value is string s && Missing.Contains(s.Trim());
    private static string Identifier(object? value)
    {
        if (Empty(value)) return "";
        if (value is double number)
        {
            if (!double.IsFinite(number) || number < 0 || number != Math.Truncate(number) || number >= 1e15)
                throw new EquipoValidationException("La cuenta y el teléfono deben contener identificadores enteros; usa texto para conservar ceros iniciales.");
            return number.ToString("0", CultureInfo.InvariantCulture);
        }
        return Text(value).Trim();
    }
    private static (decimal Original, decimal Amount) Amount(object? value)
    {
        if (Empty(value)) throw new EquipoValidationException("Falta el Total.");
        decimal original;
        if (value is string text)
        {
            var normalized = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
            if (normalized.StartsWith("MXN", StringComparison.OrdinalIgnoreCase)) normalized = normalized[3..];
            if (!Regex.IsMatch(normalized, @"^\$?-?(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]+)?$", RegexOptions.CultureInvariant))
                throw new EquipoValidationException("Total debe ser un importe como 590.0012 o $1,234.56; usa punto decimal.");
            normalized = normalized.Replace("$", "").Replace(",", "");
            if (!decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out original))
                throw new EquipoValidationException("El Total está fuera del rango permitido.");
        }
        else if (!decimal.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out original))
            throw new EquipoValidationException("Total debe ser un importe numérico finito.");
        if (original < 0) throw new EquipoValidationException("El Total no puede ser negativo.");
        var amount = decimal.Round(original, 2, MidpointRounding.ToZero);
        amount = LineasService.Total(amount.ToString(CultureInfo.InvariantCulture));
        return (original, amount);
    }
    private static TablaExcel Read(byte[] bytes)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var stream = new MemoryStream(bytes, false);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        // Telcel repeats each line in detail sheets; only the statement has the amount to import.
        var sheetNames = new List<string>();
        do { sheetNames.Add(reader.Name); } while (reader.NextResult());
        var statements = sheetNames.Where(name => Header(name) == "estadodecuenta").ToArray();
        if (statements.Length > 1)
            throw new EquipoValidationException("Hay varias hojas con el nombre Estado de cuenta. Deja una sola hoja con ese nombre para identificar los importes por línea.");
        var statement = statements.SingleOrDefault();
        reader.Reset();
        var result = new List<Fila>();
        string? sourceSheet = null;
        var summaryRows = 0;
        string[][] aliases = [["cuentahija", "account", "cuenta"], ["numerodetelefono", "numerotelefono", "telefono", "numero"], ["total", "totalcuenta"]];
        do
        {
            if (statement != null && reader.Name != statement) continue;
            int[]? columns = null;
            var rowNumber = 0;
            while (reader.Read())
            {
                rowNumber++;
                if (columns == null)
                {
                    if (rowNumber > 30) break;
                    if (reader.FieldCount > 256) throw new EquipoValidationException("El archivo contiene demasiadas columnas. Conserva únicamente la tabla de facturación.");
                    var candidates = aliases.Select(group => Enumerable.Range(0, reader.FieldCount).Where(c => group.Contains(Header(reader.GetValue(c)))).ToArray()).ToArray();
                    if (candidates.Any(c => c.Length == 0)) continue;
                    if (candidates.Any(c => c.Length > 1)) throw new EquipoValidationException("Hay encabezados repetidos de Cuenta hija, Número de teléfono o Total. Deja una sola columna de cada dato.");
                    if (sourceSheet != null)
                        throw new EquipoValidationException("No se encontró la hoja Estado de cuenta y hay varias tablas de facturación. Usa ese nombre para la hoja que contiene el Total por línea.");
                    sourceSheet = reader.Name;
                    columns = candidates.Select(c => c[0]).ToArray();
                    continue;
                }
                if (rowNumber > MaxRows + 30) throw new EquipoValidationException($"El archivo supera el límite de {MaxRows:N0} filas. Divídelo en archivos más pequeños.");
                object? Cell(int index) => index < reader.FieldCount ? reader.GetValue(index) : null;
                var accountCell = Cell(columns[0]); var phoneCell = Cell(columns[1]); var amountCell = Cell(columns[2]);
                if (Empty(accountCell) && Empty(phoneCell) && Empty(amountCell)) continue;
                // A missing account/phone is still a conflict unless this is an explicit Telcel total row.
                if (statement != null && Empty(accountCell) && Empty(phoneCell)
                    && Enumerable.Range(0, columns[0]).Any(c => Cell(c) is string label
                        && Regex.IsMatch(Header(label), @"^(?:total|subtotal)(?:general|(?:cuenta(?:padre|nacional|hija)?)?[0-9]+)?$", RegexOptions.CultureInvariant)))
                {
                    summaryRows++;
                    continue;
                }
                if (result.Count >= MaxRows) throw new EquipoValidationException($"El archivo supera el límite de {MaxRows:N0} registros.");
                var account = Text(accountCell).Trim(); var phone = Text(phoneCell).Trim();
                decimal? original = null; decimal? amount = null;
                var issues = new List<string>();
                try { account = Identifier(accountCell); } catch (EquipoValidationException e) { issues.Add(e.Message); }
                try { phone = Identifier(phoneCell); } catch (EquipoValidationException e) { issues.Add(e.Message); }
                if (account.Length == 0) issues.Add("Falta Cuenta hija.");
                if (account.Length > 0 && account.Any(c => !char.IsAsciiDigit(c))) issues.Add("La cuenta sólo puede contener números.");
                if (account.Length > 100) issues.Add("Cuenta hija no puede exceder 100 caracteres.");
                if (!Regex.IsMatch(phone, @"^[0-9\s()+-]+$", RegexOptions.CultureInvariant) || PhoneKey(phone).Length != 10)
                    issues.Add("El número de teléfono debe tener exactamente 10 dígitos.");
                else phone = PhoneKey(phone);
                try
                {
                    var parsed = Amount(amountCell); original = parsed.Original; amount = parsed.Amount;
                }
                catch (EquipoValidationException e) { issues.Add(e.Message); }
                result.Add(new Fila(rowNumber, account.Length > 120 ? account[..120] : account, phone.Length > 40 ? phone[..40] : phone,
                    original, null, amount, issues.Count == 0 ? "VALIDAR" : "CONFLICTO", null, null, null, string.Join(" ", issues), []));
            }
        } while (reader.NextResult());
        if (sourceSheet == null) throw new EquipoValidationException(statement != null
            ? $"No se encontraron los encabezados Cuenta hija, Número de teléfono y Total en las primeras 30 filas de la hoja {statement}."
            : "No se encontraron los encabezados Cuenta hija, Número de teléfono y Total en las primeras 30 filas de una hoja.");
        if (result.Count == 0) throw new EquipoValidationException("El archivo no contiene líneas para importar.");
        return new TablaExcel(result.ToArray(), new OrigenExcel(sourceSheet, sheetNames.Count - 1, summaryRows));
    }
    private async Task<Plan> Build(byte[] bytes, CancellationToken token)
    {
        var table = Read(bytes);
        var rows = table.Rows;
        var repeatedAccounts = rows.Where(r => r.account.Length > 0).GroupBy(r => AccountKey(r.account)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var repeatedPhones = rows.Where(r => PhoneKey(r.telefono).Length == 10).GroupBy(r => PhoneKey(r.telefono)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var allPhones = await db.Telefonos.AsNoTracking().ToListAsync(token);
        var byAccount = allPhones.Where(p => AccountKey(p.Account) != "").ToLookup(p => AccountKey(p.Account));
        var byPhone = allPhones.Where(p => PhoneKey(p.Numero_Telefono) != "").ToLookup(p => PhoneKey(p.Numero_Telefono));
        var byTag = allPhones.ToLookup(p => p.Service_Tag, StringComparer.OrdinalIgnoreCase);
        var deviceRows = await db.Equipos.AsNoTracking().Select(e => new Device(e.Service_Tag, e.Payroll,
            e.PayrollNavigation != null ? e.PayrollNavigation.Full_Name : null, e.Estado, e.Hostname)).ToListAsync(token);
        var deviceLookup = deviceRows.ToLookup(e => e.ServiceTag, StringComparer.OrdinalIgnoreCase);
        var existing = new Dictionary<string, Telefono>(StringComparer.OrdinalIgnoreCase);
        var devices = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
        var relevant = new HashSet<Telefono>();
        for (var i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            var duplicates = new List<string>();
            if (repeatedAccounts.Contains(AccountKey(row.account))) duplicates.Add("La Cuenta hija está repetida en el archivo.");
            if (repeatedPhones.Contains(PhoneKey(row.telefono))) duplicates.Add("El teléfono está repetido en el archivo.");
            if (duplicates.Count > 0) row = row with { accion = "CONFLICTO", detalle = string.Join(" ", new[] { row.detalle }.Concat(duplicates)).Trim() };
            if (row.accion == "CONFLICTO") { rows[i] = row; continue; }
            var accounts = byAccount[AccountKey(row.account)].ToArray(); var phones = byPhone[row.telefono].ToArray();
            foreach (var line in accounts.Concat(phones)) relevant.Add(line);
            if (accounts.Length > 1 || phones.Length > 1)
                row = row with { accion = "CONFLICTO", detalle = "La cuenta o el teléfono coincide con varios registros del sistema. Revisa los duplicados antes de importar." };
            else if (accounts.Length == 1 && phones.Length == 1 && ReferenceEquals(accounts[0], phones[0]))
            {
                var line = accounts[0]; var device = deviceLookup[line.Service_Tag].FirstOrDefault();
                if (device != null) devices[line.Service_Tag] = device;
                existing[line.Service_Tag] = line;
                row = row with { service_tag = line.Service_Tag, empleado = device?.Employee, payroll = device?.Payroll, total_anterior = line.Total_cuenta,
                    accion = line.Total_cuenta == row.total_nuevo ? "SIN_CAMBIOS" : "ACTUALIZAR",
                    detalle = line.Total_cuenta == row.total_nuevo ? "El importe ya coincide. No se modificará la línea." : "Sólo cambiará el importe. Se conservarán el empleado, el equipo, la cuenta, el teléfono y su estado." };
            }
            else if (accounts.Length != 0 || phones.Length != 0)
            {
                var assigned = accounts.Concat(phones).Distinct()
                    .Select(line => (Line: line, Device: deviceLookup[line.Service_Tag].FirstOrDefault()))
                    .Where(match => match.Device?.Payroll != null).ToArray();
                if (assigned.Length == 1)
                {
                    var (line, device) = assigned[0];
                    if (device != null) devices[line.Service_Tag] = device;
                    existing[line.Service_Tag] = line;
                    row = row with { service_tag = line.Service_Tag, empleado = device?.Employee, payroll = device?.Payroll, total_anterior = line.Total_cuenta,
                        accion = line.Total_cuenta == row.total_nuevo ? "SIN_CAMBIOS" : "ACTUALIZAR",
                        detalle = line.Total_cuenta == row.total_nuevo
                            ? "El importe ya coincide. Se conserva la cuenta, el teléfono y la asignación actuales."
                            : "Solo se actualizará el importe de la línea asignada. Se conservarán la cuenta, el teléfono, el equipo y el empleado actuales." };
                }
                else row = row with { accion = "CONFLICTO", detalle = "La cuenta y el teléfono no coinciden con una única línea asignada. Revisa los datos antes de importar." };
            }
            else
            {
                var tag = "LINEA-" + row.telefono;
                var occupied = byTag[tag].ToArray(); foreach (var line in occupied) relevant.Add(line);
                if (occupied.Length != 0 || deviceLookup[tag].Any())
                    row = row with { accion = "CONFLICTO", detalle = "El identificador interno de esta línea ya está utilizado. Revisa su historial o vinculación antes de importarla." };
                else row = row with { accion = "NUEVA", service_tag = tag, detalle = "Se agregará sin equipo ni empleado, disponible para vincularla desde Líneas." };
            }
            rows[i] = row;
        }
        var snapshot = JsonSerializer.Serialize(new {
            file = Convert.ToHexString(SHA256.HashData(bytes)), rows,
            current = relevant.OrderBy(p => p.Service_Tag, StringComparer.Ordinal).Select(p => new { p.Service_Tag, p.Account, p.Numero_Telefono, p.Total_cuenta, p.Estado }),
            devices = devices.Values.OrderBy(e => e.ServiceTag, StringComparer.Ordinal)
        });
        return new Plan(rows, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))), existing, devices, table.Source);
    }
    private static Resumen Summary(Fila[] rows) => new(rows.Count(r => r.accion == "NUEVA"), rows.Count(r => r.accion == "ACTUALIZAR"), rows.Count(r => r.accion == "SIN_CAMBIOS"), rows.Count(r => r.accion == "CONFLICTO"));
    private static async Task<byte[]> ReadBytes(Stream stream, CancellationToken token)
    {
        using var copy = new MemoryStream(); var buffer = new byte[81920]; int read;
        while ((read = await stream.ReadAsync(buffer, token)) != 0)
        {
            if (copy.Length + read > MaxFileBytes) throw new EquipoValidationException("El archivo no puede superar 20 MB.");
            copy.Write(buffer, 0, read);
        }
        if (copy.Length == 0) throw new EquipoValidationException("El archivo está vacío.");
        return copy.ToArray();
    }
    public async Task<Resultado> Preview(Stream stream, string identity, CancellationToken token)
    {
        var plan = await Build(await ReadBytes(stream, token), token); var summary = Summary(plan.Rows);
        var canConfirm = summary.conflictos == 0 && summary.nuevas + summary.actualizaciones > 0;
        var confirmation = canConfirm ? protector.Protect(JsonSerializer.Serialize(new Confirmation(identity, plan.Fingerprint, DateTimeOffset.UtcNow.AddMinutes(20)))) : null;
        return new Resultado(true, summary.conflictos > 0 ? "Corrige los conflictos antes de confirmar. No se ha modificado ninguna línea."
            : canConfirm ? "Revisa las altas y los importes antes de confirmar. Las asignaciones se conservarán."
            : "Todas las líneas ya coinciden. No hay cambios que aplicar.", summary, plan.Rows, confirmation, canConfirm, false, 0, plan.Source);
    }
    public async Task<Resultado> Import(Stream stream, string? confirmation, string identity, string? actor, string filename, CancellationToken token)
    {
        Confirmation expected;
        try { expected = JsonSerializer.Deserialize<Confirmation>(protector.Unprotect(confirmation ?? "")) ?? throw new JsonException(); }
        catch (Exception e) when (e is CryptographicException or JsonException or ArgumentException)
        { throw new EquipoValidationException("Primero genera la vista previa y confirma los cambios desde esa ventana.", 409); }
        if (expected.Identity != identity || expected.Expires <= DateTimeOffset.UtcNow)
            throw new EquipoValidationException("La vista previa venció o pertenece a otra sesión. Vuelve a revisar el archivo.", 409);
        var bytes = await ReadBytes(stream, token);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var plan = await Build(bytes, token); var summary = Summary(plan.Rows);
        if (expected.Fingerprint != plan.Fingerprint || summary.conflictos != 0)
            throw new EquipoValidationException("El archivo o las líneas cambiaron desde la vista previa. No se guardó nada; vuelve a revisar los cambios.", 409);
        foreach (var row in plan.Rows)
        {
            if (row.accion == "NUEVA")
            {
                var phone = new Telefono { Service_Tag = row.service_tag!, Account = row.account, Numero_Telefono = row.telefono, Total_cuenta = row.total_nuevo, Estado = "Activa" };
                equipment.ValidateLengths(phone); db.Telefonos.Add(phone);
            }
            else if (row.accion == "ACTUALIZAR")
            {
                var phone = plan.Existing[row.service_tag!]; db.Telefonos.Attach(phone);
                phone.Total_cuenta = row.total_nuevo;
                db.Entry(phone).Property(p => p.Total_cuenta).IsModified = true;
            }
        }
        var detail = $"Carga masiva desde Excel ({Path.GetFileName(filename)}): {summary.nuevas} líneas agregadas, "
            + $"{summary.actualizaciones} importes actualizados; {summary.sin_cambios} líneas sin cambios";
        equipment.Movement(new Equipo { Service_Tag = "Lineas-CargaMasiva" }, "CARGA_MASIVA", detail[..Math.Min(detail.Length, 1000)], null, null, actor, ModulosHistorial.Lineas);
        await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return new Resultado(true, $"Se agregaron {summary.nuevas} líneas y se actualizaron {summary.actualizaciones} importes. Las asignaciones se conservaron.", summary, plan.Rows, null, false, true, summary.nuevas + summary.actualizaciones, plan.Source);
    }
    public async Task<byte[]> Export()
    {
        var rows = (await lines.List()).Cast<Dictionary<string, object?>>().ToArray();
        if (rows.Length == 0) throw new EquipoValidationException("No hay líneas telefónicas para exportar.", 404);
        var tags = rows.Select(r => (string)r["Service_Tag"]!).ToArray();

        var devices = await equipment.Query.AsNoTracking().Where(e => tags.Contains(e.Service_Tag)).ToDictionaryAsync(e => e.Service_Tag);
        var values = new List<object?[]> { new object?[] { "Service Tag", "Número de Teléfono", "Account", "Total Cuenta", "Estado", "CC" } };
        values.AddRange(rows.Select(r => new object?[] { r["Service_Tag"], r["Numero_Telefono"], r["Account"], r["Total_cuenta"] is decimal amount ? amount.ToString("0.00", CultureInfo.InvariantCulture) : null, r["Estado"], devices.GetValueOrDefault((string)r["Service_Tag"]!)?.PayrollNavigation?.CC }));
        using var output = new MemoryStream(); output.Write(EquiposExcel.Template(false)); output.Position = 0;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, true))
        {
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sheetData = new XElement(ns + "sheetData");
            for (var r = 0; r < values.Count; r++)
            {
                var row = new XElement(ns + "row", new XAttribute("r", r + 1));
                for (var c = 0; c < values[r].Length; c++)
                {
                    var v = values[r][c]; if (v == null) continue;
                    var cell = new XElement(ns + "c", new XAttribute("r", $"{(char)('A' + c)}{r + 1}"), new XAttribute("t", v is int ? "n" : "inlineStr"));
                    cell.Add(v is int ? new XElement(ns + "v", Text(v)) : new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Text(v))));
                    row.Add(cell);
                }
                sheetData.Add(row);
            }
            var columns = new XElement(ns + "cols", Enumerable.Range(0, 6).Select(c =>
                new XElement(ns + "col", new XAttribute("min", c + 1), new XAttribute("max", c + 1),
                    new XAttribute("width", Math.Min(255, Math.Max(14, values.Max(row => Text(row[c]).Length) + 3))), new XAttribute("customWidth", 1))));
            var sheet = new XElement(ns + "worksheet", columns, sheetData);
            XDocument workbook; using (var input = zip.GetEntry("xl/workbook.xml")!.Open()) workbook = XDocument.Load(input);
            workbook.Descendants(ns + "sheet").Single().SetAttributeValue("name", "Líneas Telefónicas");
            void Replace(string path, XNode xml) { zip.GetEntry(path)!.Delete(); using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false)); writer.Write(xml.ToString()); }
            Replace("xl/workbook.xml", workbook); Replace("xl/worksheets/sheet1.xml", sheet);
        }
        return output.ToArray();
    }
}


