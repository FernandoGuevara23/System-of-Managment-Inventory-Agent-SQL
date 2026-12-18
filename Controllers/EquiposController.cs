using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Models;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Route("api/equipos")]
public sealed class EquiposController(InventarioDbContext db, EquiposService service, EquiposExcel excel, ILogger<EquiposController> logger) : ControllerBase
{
    private IActionResult Error(int status, string error) => StatusCode(status, new { success = false, error });
    private static IQueryable<Movimientos_Equipo> FilterModule(IQueryable<Movimientos_Equipo> query, string module)
    {
        var legacy = query.Where(x => x.Modulo == null);
        var legacyModule = module switch
        {
            ModulosHistorial.Cartas => legacy.Where(x => x.Accion.ToUpper() == "PARTICIPANTE_AGREGADO"
                || x.Accion.ToUpper() == "PARTICIPANTE_RETIRADO" || x.Accion.ToLower().StartsWith("carta_")
                || x.Service_Tag.ToUpper().StartsWith("CARTA-") || x.Detalle.ToLower().Contains("carta responsiva")),
            ModulosHistorial.Scrap => legacy.Where(x => x.Accion.ToLower().Contains("scrap")
                || x.Accion.ToLower().Contains("recicladora") || x.Service_Tag.ToUpper().StartsWith("SCRAP-")
                || x.Detalle.ToLower().Contains("scrap")),
            ModulosHistorial.Donaciones => legacy.Where(x => x.Accion.ToLower().Contains("donacion")
                || x.Service_Tag.ToUpper().StartsWith("DONACION-") || x.Detalle.ToLower().Contains("donacion")
                || x.Detalle.ToLower().Contains("donación")),
            ModulosHistorial.Produccion => legacy.Where(x => x.Accion.ToLower().Contains("produccion")
                || x.Service_Tag.ToUpper().StartsWith("PRODUCCION-") || x.Detalle.ToLower().Contains("produccion")
                || x.Detalle.ToLower().Contains("producción")),
            ModulosHistorial.Ventas => legacy.Where(x => x.Accion.ToLower().Contains("venta")
                || x.Service_Tag.ToUpper().StartsWith("VENTA-") || x.Detalle.ToLower().Contains("venta")),
            ModulosHistorial.Lineas => legacy.Where(x => x.Accion.ToLower().Contains("linea")
                || x.Accion.ToLower().Contains("línea") || x.Service_Tag.ToUpper().StartsWith("LINEA-")
                || x.Service_Tag.ToUpper().StartsWith("LINEAS-") || x.Detalle.ToLower().Contains("linea")
                || x.Detalle.ToLower().Contains("línea")),
            ModulosHistorial.Empleados => legacy.Where(x => x.Service_Tag.ToUpper().StartsWith("EMPLEADO-")
                || x.Service_Tag.ToUpper().StartsWith("EMPLEADOS-") || x.Detalle.ToLower().Contains("empleado")),
            ModulosHistorial.Equipos => legacy.Where(x => !(x.Accion.ToUpper() == "PARTICIPANTE_AGREGADO"
                || x.Accion.ToUpper() == "PARTICIPANTE_RETIRADO" || x.Accion.ToLower().StartsWith("carta_")
                || x.Service_Tag.ToUpper().StartsWith("CARTA-") || x.Detalle.ToLower().Contains("carta responsiva")
                || x.Accion.ToLower().Contains("scrap") || x.Accion.ToLower().Contains("recicladora")
                || x.Service_Tag.ToUpper().StartsWith("SCRAP-") || x.Detalle.ToLower().Contains("scrap")
                || x.Accion.ToLower().Contains("donacion") || x.Service_Tag.ToUpper().StartsWith("DONACION-")
                || x.Detalle.ToLower().Contains("donacion") || x.Detalle.ToLower().Contains("donación")
                || x.Accion.ToLower().Contains("produccion") || x.Service_Tag.ToUpper().StartsWith("PRODUCCION-")
                || x.Detalle.ToLower().Contains("produccion") || x.Detalle.ToLower().Contains("producción")
                || x.Accion.ToLower().Contains("venta") || x.Service_Tag.ToUpper().StartsWith("VENTA-")
                || x.Detalle.ToLower().Contains("venta") || x.Accion.ToLower().Contains("linea")
                || x.Accion.ToLower().Contains("línea") || x.Service_Tag.ToUpper().StartsWith("LINEA-")
                || x.Service_Tag.ToUpper().StartsWith("LINEAS-") || x.Detalle.ToLower().Contains("linea")
                || x.Detalle.ToLower().Contains("línea") || x.Service_Tag.ToUpper().StartsWith("EMPLEADO-")
                || x.Service_Tag.ToUpper().StartsWith("EMPLEADOS-") || x.Detalle.ToLower().Contains("empleado"))),
            _ => legacy.Where(x => false),
        };

        return query.Where(x => x.Modulo == module).Concat(legacyModule);
    }

    [HttpGet("plantilla-excel")]
    public IActionResult Template() => File(EquiposExcel.Template(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "plantilla_equipos.xlsx");
    [HttpPost("cargar-excel")]
    public Task<IActionResult> Import() => ProcessExcel(false);
    [HttpPost("cargar-excel/preview")]
    public Task<IActionResult> PreviewExcel() => ProcessExcel(true);
    private async Task<IActionResult> ProcessExcel(bool preview)
    {
        if (!Request.HasFormContentType) return Error(400, "No se proporcionó ningún archivo");
        try
        {
            var form = await Request.ReadFormAsync(); var file = form.Files.GetFile("archivo");
            if (file == null) return Error(400, "No se proporcionó ningún archivo");
            if (file.FileName == "") return Error(400, "No se seleccionó ningún archivo");
            if (file.Length == 0 || file.Length > 20 * 1024 * 1024) return Error(400, "El archivo debe contener datos y pesar como máximo 20 MB.");
            if (!new[] { ".xlsx", ".xls" }.Contains(Path.GetExtension(file.FileName).ToLowerInvariant())) return Error(400, "Selecciona un archivo Excel .xlsx o .xls.");
            if (!preview && (!bool.TryParse(form["confirmar"].ToString(), out var confirmed) || !confirmed))
                return Error(400, "Revisa la vista previa y confirma la importación.");
            var incluirPayrollInexistente = bool.TryParse(form["incluirPayrollInexistente"].ToString(), out var incluir) && incluir;
            var selectionsText = form["resoluciones"].ToString();
            EquiposExcel.TypeSelection[]? selections = null;
            if (!string.IsNullOrWhiteSpace(selectionsText))
            {
                if (selectionsText.Length > 2_000_000) return Error(400, "La selección de tipos supera el tamaño permitido.");
                try { selections = JsonSerializer.Deserialize<EquiposExcel.TypeSelection[]>(selectionsText, new JsonSerializerOptions { MaxDepth = 8 }); }
                catch (JsonException) { return Error(400, "La selección de tipos no es válida. Revisa nuevamente el archivo."); }
            }
            await using var stream = new MemoryStream(); await file.CopyToAsync(stream, HttpContext.RequestAborted); stream.Position = 0;
            if (preview) return Ok(new { success = true, data = await excel.Preview(stream, HttpContext.RequestAborted, selections, incluirPayrollInexistente) });
            var result = await excel.Confirm(stream, User.FindFirstValue(ClaimTypes.Name), HttpContext.RequestAborted, selections, incluirPayrollInexistente);
            if (!result.success) return Conflict(new { success = false, error = "No hay filas válidas para importar. Revisa los errores; ningún equipo fue guardado.", data = result.data });
            var omitidos = result.data.detalle_equipos.Count(e => e.omitido);
            var errores = result.data.detalle_equipos.Count(e => !e.validado && !e.existente);
            var omittedSummary = omitidos == 1 ? "1 equipo omitido" : $"{omitidos} equipos omitidos";
            var errorSummary = errores == 1 ? "1 fila con error no agregada" : $"{errores} filas con error no agregadas";
            var message = omitidos == 0 && errores == 0
                ? $"Se procesaron {result.cantidad} equipos desde el archivo Excel"
                : $"Se agregaron {result.cantidad} equipos; {omittedSummary} por payroll inexistente y {errorSummary}.";
            return Ok(new { success = true, confirmado = true, data = result.data, message });
        }
        catch (EquipoValidationException e) { return Error(400, e.Message); }
        catch (Exception e) when (e is not OperationCanceledException)
        { logger.LogWarning(e, "Falló importación Excel de equipos"); return Error(400, "Error al procesar Excel: comprueba el archivo, duplicados, referencias y límites de campos."); }
    }
    [HttpGet("total")]
    public async Task<IActionResult> Total() => Ok(new { success = true, total_equipos = await db.Equipos.CountAsync() });
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var query = service.Query.AsNoTracking().Where(x => !db.Equipos_liberados.Any(l => l.Service_Tag == x.Service_Tag));
        var qs = Request.Query;
        if (!new[] { "page", "page_size", "q", "view", "category", "carta_filter" }.Any(qs.ContainsKey))
        { var all = await service.DtosWithLoanState(await query.ToListAsync()); return Ok(new { success = true, data = all, total = all.Length }); }
        string Param(string key, string fallback = "") => qs.ContainsKey(key) ? qs[key].ToString() : fallback;
        if (!int.TryParse(Param("page", "1"), out var page) || !int.TryParse(Param("page_size", "25"), out var size)) return Error(400, "La página y el tamaño de página deben ser números enteros.");
        if (page < 1 || size < 1 || size > 100) return Error(400, "La página debe ser positiva y el tamaño debe estar entre 1 y 100.");
        var search = Param("q").Trim(); var view = Param("view", "todos").Trim().ToLowerInvariant(); var category = Param("category").Trim(); var card = Param("carta_filter", "TODOS").Trim().ToUpperInvariant();
        if (search.Length > 100) return Error(400, "La búsqueda no puede exceder 100 caracteres.");
        if (!new[] { "todos", "disponibles", "asignados", "prestados", "proyectos" }.Contains(view)) return Error(400, "El filtro de inventario no es válido.");
        if (!new[] { "TODOS", "INDIVIDUAL", "COMPARTIDA", "SIN_ENVIAR" }.Contains(card)) return Error(400, "El filtro de carta no es válido.");
        if (category.Length > 50) return Error(400, "La categoría no puede exceder 50 caracteres.");
        var active = query.Where(x => x.Estado.Trim().ToLower() != "inactivo");
        var loanCandidates = await active.Where(x => x.Payroll != null
                && (x.Estado.Trim().ToLower() == "reasignado" || x.Estado.Trim().ToLower() == "prestado"))
            .Select(x => x.Service_Tag).ToListAsync();
        var loanedTags = await service.LoanedTags(loanCandidates);
        var loanedArray = loanedTags.ToArray();
        var counts = new { registros = await query.CountAsync(), total = await active.CountAsync(), disponibles = await active.CountAsync(x => x.PayrollNavigation == null), asignados = await active.CountAsync(x => x.Payroll != null && x.PayrollNavigation != null && !loanedArray.Contains(x.Service_Tag)), prestados = await active.CountAsync(x => x.Payroll != null && loanedArray.Contains(x.Service_Tag)), con_proyecto = await active.CountAsync(x => x.Id_ProyectoNavigation != null && x.Id_ProyectoNavigation.Nombre_Proyecto.Trim() != "") };
        query = active;
        if (view == "disponibles") query = query.Where(x => x.PayrollNavigation == null);
        if (view == "asignados") query = query.Where(x => x.Payroll != null && x.PayrollNavigation != null && !loanedArray.Contains(x.Service_Tag));
        if (view == "prestados") query = query.Where(x => x.Payroll != null && loanedArray.Contains(x.Service_Tag));
        if (view == "proyectos") query = query.Where(x => x.Id_ProyectoNavigation != null && x.Id_ProyectoNavigation.Nombre_Proyecto.Trim() != "");
        if (category.Length > 0)
        {
            category = new string(category.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
            query = query.Where(x => x.Tipo_Equipo.Trim().ToLower().Replace("á", "a").Replace("é", "e").Replace("í", "i").Replace("ó", "o").Replace("ú", "u").Replace("ü", "u").Replace("ñ", "n") == category);
        }
        if (search.Length > 0)
        {
            var pattern = "%" + search.ToLowerInvariant() + "%";
            query = query.Where(x => EF.Functions.Like(x.Service_Tag.ToLower(), pattern) || EF.Functions.Like(x.Marca.ToLower(), pattern) || EF.Functions.Like(x.Modelo.ToLower(), pattern) || EF.Functions.Like(x.Hostname!.ToLower(), pattern) || EF.Functions.Like(x.MAC!.ToLower(), pattern) || x.IMEI != null && EF.Functions.Like(x.IMEI.ToLower(), pattern) || db.Telefonos.Any(t => t.Service_Tag == x.Service_Tag && t.Numero_Telefono != null && EF.Functions.Like(t.Numero_Telefono.ToLower(), pattern)) || EF.Functions.Like(x.Estado.ToLower(), pattern) || EF.Functions.Like(x.Trace!.ToLower(), pattern) || EF.Functions.Like(x.Payroll.ToString()!, pattern) || (x.PayrollNavigation != null && (EF.Functions.Like(x.PayrollNavigation.Full_Name!.ToLower(), pattern) || EF.Functions.Like(x.PayrollNavigation.Payroll.ToString(), pattern))));
        }
        if (card is "COMPARTIDA" or "INDIVIDUAL")
        {
            var latestIds = db.cartas_responsivas.GroupBy(c => c.service_tag).Select(g => g.Max(c => c.id));
            var latest = await db.cartas_responsivas.AsNoTracking().Where(c => latestIds.Contains(c.id) && CartasService.Active.Contains(c.estado)).ToListAsync();
            var matchingTags = latest.Where(c => {
                var shared = c.tipo_carta == "COMPARTIDA" && CartasService.ActiveCoResponsibilities(c,
                    System.Text.Json.Nodes.JsonNode.Parse(c.datos_json ?? "{}") as System.Text.Json.Nodes.JsonObject ?? new()).Count > 0;
                return card == "COMPARTIDA" ? shared : !shared;
            }).Select(c => c.service_tag).ToArray();
            query = query.Where(x => matchingTags.Contains(x.Service_Tag));
        }
        else if (card == "SIN_ENVIAR")
            query = query.Where(x => db.cartas_responsivas.Any(c => c.service_tag == x.Service_Tag && c.id == db.cartas_responsivas.Where(t => t.service_tag == x.Service_Tag).Max(t => (int?)t.id) && c.estado == card));
        var total = await query.CountAsync(); var pages = (int)Math.Ceiling(total / (double)size); page = Math.Min(page, Math.Max(pages, 1));
        var data = await service.DtosWithLoanState(await query.OrderBy(x => x.Service_Tag).Skip((page - 1) * size).Take(size).ToListAsync());
        return Ok(new { success = true, data, total, pagination = new { page, page_size = size, total, total_pages = pages }, counts });
    }
    [HttpGet("ultimo-service-tag")]
    public async Task<IActionResult> Last()
    {
        var records = await db.Equipos.Select(x => new { tag = x.Service_Tag, date = x.Fecha_Creacion }).ToListAsync();
        records.AddRange(await db.Movimientos_Equipos.Where(x => x.Accion == "CREACION" && EF.Functions.Like(x.Detalle.ToLower(), "equipo agregado%")).Select(x => new { tag = x.Service_Tag, date = x.Fecha }).ToListAsync());
        return Ok(new { success = true, data = new Dictionary<string, object?> { ["Service_Tag"] = records.OrderByDescending(x => x.date).FirstOrDefault()?.tag } });
    }
    [HttpGet("{tag}")]
    public async Task<IActionResult> Get(string tag)
    {
        var rows = await service.DtosWithLoanState(await service.Query.AsNoTracking().Where(x => x.Service_Tag == tag).ToListAsync());
        return rows.Length == 0 ? Error(404, "Equipo no encontrado") : Ok(new { success = true, data = rows[0] });
    }
    [HttpGet("buscar/{name}")]
    public async Task<IActionResult> Search(string name) => Ok(new { success = true, data = await service.DtosWithLoanState(await service.Query.AsNoTracking().Where(x => x.PayrollNavigation != null && EF.Functions.Like(x.PayrollNavigation.Full_Name!.ToLower(), "%" + name.ToLower() + "%")).ToListAsync()) });
    [HttpGet("historial")]
    [HttpGet("{tag}/historial")]
    public async Task<IActionResult> History(string? tag = null)
    {
        if (!int.TryParse(Request.Query["page"].FirstOrDefault() ?? "1", out var page)
            || !int.TryParse(Request.Query["page_size"].FirstOrDefault() ?? "1000", out var pageSize)
            || page < 1 || pageSize < 1 || pageSize > 1000)
            return Error(400, "La página debe ser positiva y el tamaño de página debe estar entre 1 y 1,000.");

        var query = db.Movimientos_Equipos.AsNoTracking().Where(x => tag == null || x.Service_Tag == tag);
        var search = Request.Query["q"].FirstOrDefault()?.Trim().ToLowerInvariant() ?? "";
        if (search.Length > 0)
        {
            query = query.Where(x => x.Service_Tag.ToLower().Contains(search)
                || x.Accion.ToLower().Contains(search)
                || x.Detalle.ToLower().Contains(search)
                || (x.Usuario != null && x.Usuario.ToLower().Contains(search))
                || x.Id.ToString().Contains(search));
        }

        var module = Request.Query["module"].FirstOrDefault()?.Trim().ToLowerInvariant() ?? "";
        if (module != "" && module != "todos")
        {
            var moduleKey = module switch
            {
                "equipos" => ModulosHistorial.Equipos,
                "cartas responsivas" => ModulosHistorial.Cartas,
                "scrap" => ModulosHistorial.Scrap,
                "donaciones" => ModulosHistorial.Donaciones,
                "producción" or "produccion" => ModulosHistorial.Produccion,
                "ventas" => ModulosHistorial.Ventas,
                "líneas" or "lineas" => ModulosHistorial.Lineas,
                "empleados" => ModulosHistorial.Empleados,
                _ => null
            };
            if (moduleKey is null) return Error(400, "El módulo seleccionado no es válido.");
            query = FilterModule(query, moduleKey);
        }

        var total = await query.CountAsync();
        var rows = await query.OrderByDescending(x => x.Fecha).ThenByDescending(x => x.Id)
            .Skip((int)Math.Min((long)(page - 1) * pageSize, int.MaxValue)).Take(pageSize).ToListAsync();
        var data = rows.Select(x => new Dictionary<string, object?> { ["Id"] = x.Id, ["Modulo"] = x.Modulo, ["Service_Tag"] = x.Service_Tag, ["Accion"] = x.Accion, ["Hostname"] = x.Hostname, ["Detalle"] = x.Detalle, ["Payroll_Anterior"] = x.Payroll_Anterior, ["Payroll_Nuevo"] = x.Payroll_Nuevo, ["Usuario"] = x.Usuario, ["Fecha"] = x.Fecha.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture) });
        return Ok(new { success = true, data, pagination = new { page, page_size = pageSize, total, total_pages = (int)Math.Ceiling(total / (double)pageSize) } });
    }
    [HttpGet("historial/exportar")]
    public async Task<IActionResult> ExportHistory() => File(await excel.ExportHistory(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "historial_general.xlsx");
    private async Task<IActionResult> Write(Func<Task<string>> action, string? message = null, int status = 200)
    {
        try { var tag = await action(); db.ChangeTracker.Clear(); var rows = await service.DtosWithLoanState(await service.Query.AsNoTracking().Where(x => x.Service_Tag == tag).ToListAsync()); return message == null ? StatusCode(status, new { success = true, data = rows.FirstOrDefault() }) : StatusCode(status, new { success = true, message, data = rows.FirstOrDefault() }); }
        catch (EquipoValidationException e) { return Error(e.Status, e.Message); }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "No se pudo guardar equipo. Error de base de datos: {DatabaseError}", e.GetBaseException().Message);
            var sqlError = e.GetBaseException() as SqlException;
            var databaseMessage = sqlError?.Number switch
            {
                2601 or 2627 => "No se pudo guardar porque el equipo o uno de sus datos ya está registrado.",
                547 => ForeignKeyErrorMessage(sqlError),
                8152 or 2628 => "No se pudo guardar porque un campo supera el tamaño permitido por la base de datos. Revisa Trace y los datos del equipo.",
                _ => "No se pudo guardar el equipo. Comprueba duplicados, referencias y límites de campos."
            };
            return Error(400, databaseMessage);
        }
    }

    private static string ForeignKeyErrorMessage(SqlException? exception)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            exception?.Message ?? string.Empty,
            "(?:FOREIGN KEY|constraint)\\s+[\\\"'](?<name>[^\\\"']+)[\\\"']",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success
            ? $"No se pudo guardar: la referencia '{match.Groups["name"].Value}' no es válida. Revisa el empleado o los datos relacionados del equipo."
            : "No se pudo guardar porque una referencia relacionada no es válida. Revisa el empleado o los datos relacionados del equipo.";
    }

    [HttpPost]
    public Task<IActionResult> Create([FromBody] Dictionary<string, JsonElement> data) => Write(() => service.Create(data, User.FindFirstValue(ClaimTypes.Name)), status: 201);
    [HttpPut("{tag}")]
    public Task<IActionResult> Update(string tag, [FromBody] Dictionary<string, JsonElement> data) => Write(async () => {
        if (data.Count == 0) throw new EquipoValidationException("No se proporcionaron datos para actualizar");
        data.Remove("UserName"); data.Remove("Usuario"); await service.Update(tag, data, User.FindFirstValue(ClaimTypes.Name)); return tag;
    }, "Equipo actualizado exitosamente");
    [HttpPut("{tag}/reasignar")]
    public Task<IActionResult> Reassign(string tag, [FromBody] Dictionary<string, JsonElement> data) => Write(async () => {
        var raw = EquiposService.Value(data, "Payroll");
        if (string.IsNullOrEmpty(raw)) throw new EquipoValidationException("Se requiere el Payroll destino");
        if (!int.TryParse(raw, out var payroll)) throw new EquipoValidationException("El Payroll destino no es válido");
        var id = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var actor = (await db.Administradors.FindAsync(id))?.UserName;
        if (string.IsNullOrWhiteSpace(actor)) throw new EquipoValidationException("No se recibió el usuario de la sesión");
        await service.Reassign(tag.Trim(), payroll, actor); return tag.Trim();
    }, "Equipo reasignado correctamente");
    [HttpPut("{tag}/prestar")]
    public Task<IActionResult> Lend(string tag, [FromBody] Dictionary<string, JsonElement> data) => Write(async () => {
        var raw = EquiposService.Value(data, "Payroll");
        if (string.IsNullOrEmpty(raw)) throw new EquipoValidationException("Se requiere el Payroll del empleado destino");
        if (!int.TryParse(raw, out var payroll)) throw new EquipoValidationException("El Payroll del empleado destino no es válido");
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            throw new EquipoValidationException("No se pudo identificar al administrador de la sesión.", 401);
        var actor = (await db.Administradors.FindAsync(id))?.UserName;
        if (string.IsNullOrWhiteSpace(actor)) throw new EquipoValidationException("No se recibió el usuario de la sesión", 401);
        await service.Lend(tag.Trim(), payroll, actor); return tag.Trim();
    }, "Equipo prestado correctamente");
    [HttpPut("{tag}/regresar-stock")]
    public Task<IActionResult> ReturnToStock(string tag, [FromBody] Dictionary<string, JsonElement> data) => Write(async () => {
        if (EquiposService.Value(data, "confirmar_cierre") != "True" && EquiposService.Value(data, "confirmar_cierre") != "true")
            throw new EquipoValidationException("Confirma el regreso a stock y el cierre de las cartas abiertas.");
        if (!int.TryParse(EquiposService.Value(data, "payroll_titular"), out var owner))
            throw new EquipoValidationException("Se requiere la nómina del titular de la asignación.");
        await service.ReturnToStock(tag.Trim(), owner, User.FindFirstValue(ClaimTypes.Name));
        return tag.Trim();
    }, "Equipo devuelto a stock como Disponible");

    [HttpPut("{tag}/activar")]
    public Task<IActionResult> Activate(string tag) => Write(async () => { await service.Activate(tag.Trim(), User.FindFirstValue(ClaimTypes.Name)); return tag.Trim(); }, "Equipo reactivado correctamente");
    [HttpDelete("{tag}")]
    public async Task<IActionResult> Delete(string tag)
    {
        try { await service.Delete(tag); return Ok(new { success = true, message = "Equipo eliminado correctamente" }); }
        catch (EquipoValidationException e) { return Error(e.Status, e.Message); }
        catch (DbUpdateException e) { logger.LogWarning(e, "No se pudo eliminar equipo"); return Error(404, "No se pudo eliminar el equipo."); }
    }
}


