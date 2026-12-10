using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed class EquipoValidationException(string message, int status = 400) : Exception(message)
{ public int Status { get; } = status; }

public sealed class EquiposService(InventarioDbContext db)
{
    internal const string CellphoneCategory = "CELLPHONE";
    internal const string LoanedState = "Prestado";
    internal const string LoanedStorageState = "Reasignado";
    internal static bool HasActiveLine(Telefono? phone) => !string.IsNullOrWhiteSpace(phone?.Numero_Telefono) && string.Equals(phone.Estado?.Trim(), "Activa", StringComparison.OrdinalIgnoreCase);
    public IQueryable<Equipo> Query => db.Equipos.Include(x => x.PayrollNavigation).Include(x => x.Id_ProyectoNavigation).Include(x => x.Tipo_EquipoNavigation);
    public async Task<HashSet<string>> LoanedTags(IEnumerable<string> tags)
    {
        var requested = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requested.Length == 0) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var movements = await db.Movimientos_Equipos.AsNoTracking()
            .Where(m => requested.Contains(m.Service_Tag) && (m.Accion == "PRESTAMO" || m.Accion == "DEVOLUCION_PRESTAMO"))
            .OrderByDescending(m => m.Fecha).ThenByDescending(m => m.Id)
            .Select(m => new { m.Service_Tag, m.Accion })
            .ToListAsync();
        return movements.GroupBy(m => m.Service_Tag, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.First().Accion == "PRESTAMO")
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
    public async Task<bool> IsLoaned(string tag) => (await LoanedTags([tag])).Contains(tag);
    public async Task<object[]> DtosWithLoanState(IEnumerable<Equipo> equipment)
    {
        var rows = equipment.ToArray();
        var loanedTags = await LoanedTags(rows.Select(row => row.Service_Tag));
        var dtos = await Dtos(rows);
        for (var i = 0; i < rows.Length; i++)
            if (loanedTags.Contains(rows[i].Service_Tag) && rows[i].Payroll != null)
                ((Dictionary<string, object?>)dtos[i])["Estado"] = LoanedState;
        return dtos;
    }
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string? UpperText(string? value) => Clean(value)?.ToUpperInvariant();
    private static string Py(object? value) => value?.ToString() ?? "None";
    public static string? Value(Dictionary<string, JsonElement> data, string key) => data.TryGetValue(key, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;
    internal static bool IsCellphoneCategory(string? category) => string.Equals(category?.Trim(), CellphoneCategory, StringComparison.OrdinalIgnoreCase);
    private async Task<Equipo> Find(string tag, int status = 400) => await Query.FirstOrDefaultAsync(x => x.Service_Tag == tag) ?? throw new EquipoValidationException("Equipo no encontrado", status);
    internal async Task CheckCc(int? payroll)
    {
        if (!await db.Empleados.AnyAsync(x => x.Payroll == payroll && x.Estado && x.CC != null))
            throw new EquipoValidationException("El teléfono debe estar asignado a un empleado activo con CC.");
    }
    internal async Task<string> PhoneNumber(string value, string? except = null)
    {
        var number = Regex.Replace(value, "[^0-9]", "");
        if (number.Length == 0) throw new EquipoValidationException("El número de teléfono es obligatorio.");
        if (number.Length > 20) throw new EquipoValidationException("El número de teléfono no puede exceder 20 dígitos.");
        var numbers = await db.Telefonos.Where(x => x.Service_Tag != except && x.Numero_Telefono != null).Select(x => x.Numero_Telefono!).ToListAsync();
        const string separators = " -()+./:\\\t\r\n\u00a0";
        if (numbers.Any(x => new string(x.Trim().Where(c => !separators.Contains(c)).ToArray()) == number))
            throw new EquipoValidationException("El número de teléfono ya está registrado en otra línea.");
        return number;
    }
    private async Task<Catalogos_Tipos_Equipo> Type(string? name)
    {
        var key = (name ?? "").Trim().ToLowerInvariant();
        return await db.Catalogos_Tipos_Equipos.FirstOrDefaultAsync(x => x.Nombre_Tipo_Equipo.Trim().ToLower() == key)
            ?? throw new EquipoValidationException("El tipo de equipo seleccionado no existe en el catálogo");
    }
    private async Task<Catalogos_Tipos_Equipo> TypeFor(Equipo equipment)
    {
        if (equipment.Tipo_Equipo_Id is int id && await db.Catalogos_Tipos_Equipos.FindAsync(id) is Catalogos_Tipos_Equipo type) return type;
        return await Type(equipment.Tipo_Equipo);
    }
    internal async Task<bool> IsCellphone(Equipo equipment) => IsCellphoneCategory((await TypeFor(equipment)).Categoria);
    private async Task<int?> Project(string? name)
    {
        name = Clean(name);
        if (name == null) return null;
        return (await db.Proyectos.FirstOrDefaultAsync(x => x.Nombre_Proyecto == name))?.Id
            ?? throw new EquipoValidationException("El proyecto seleccionado no existe");
    }
    public void Movement(Equipo e, string action, string detail, int? before, int? after, string? actor, string modulo = ModulosHistorial.Equipos)
        => db.Movimientos_Equipos.Add(new Movimientos_Equipo { Modulo = modulo, Service_Tag = e.Service_Tag, Hostname = e.Hostname, Accion = action, Detalle = detail, Payroll_Anterior = before, Payroll_Nuevo = after, Usuario = Clean(actor), Fecha = DateTime.UtcNow });
    internal void ValidateLengths(object entity)
    {
        var metadata = db.Model.FindEntityType(entity.GetType())!;
        foreach (var p in metadata.GetProperties())
        {
            var value = p.PropertyInfo?.GetValue(entity);
            if (value is string text && p.GetMaxLength() is int max && text.Length > max)
                throw new EquipoValidationException(p.Name == "Hostname" ? "El Hostname no puede exceder 50 caracteres" : $"El campo {p.Name} no puede exceder {max} caracteres");
            if (!p.IsNullable && p.ClrType == typeof(string) && value == null)
                throw new EquipoValidationException($"El campo {p.Name} es obligatorio");
        }
    }
    internal async Task CheckTag(string tag)
    {
        if (tag.StartsWith("LINEA-", StringComparison.OrdinalIgnoreCase) && tag.Length == 16 && tag[6..].All(char.IsAsciiDigit))
            throw new EquipoValidationException("El identificador LINEA- seguido de diez dígitos está reservado para líneas sin equipo. Usa el Service Tag físico del equipo.");
        var key = tag.ToLowerInvariant();
        if (await db.Equipos.AnyAsync(x => x.Service_Tag.Trim().ToLower() == key)) throw new EquipoValidationException($"El Service Tag ya existe: {tag}");
        if (await db.Equipos_liberados.AnyAsync(x => x.Service_Tag.Trim().ToLower() == key)) throw new EquipoValidationException($"El Service Tag {tag} ya aparece en la tabla de liberaciones y no se puede volver a registrar");
        if (await db.Movimientos_Equipos.AnyAsync(x => x.Service_Tag.Trim().ToLower() == key && x.Accion.ToLower() == "creacion")) throw new EquipoValidationException($"El Service Tag {tag} ya tiene un registro de creación en el historial y no se puede volver a registrar");
    }
    public async Task<string> Create(Dictionary<string, JsonElement> data, string? actor)
    {
        string? V(string key) => Value(data, key);
        if (new[] { "Service_Tag", "Marca", "Modelo", "Tipo_Equipo" }.Any(k => string.IsNullOrEmpty(V(k)))) throw new EquipoValidationException("Se requieren Service Tag, marca, modelo y tipo de equipo");
        var tag = UpperText(V("Service_Tag")) ?? throw new EquipoValidationException("Se requiere Service Tag");
        await CheckTag(tag);
        int? payroll = null;
        if (Clean(V("Payroll")) is string raw) payroll = int.TryParse(raw, out var p) ? p : throw new EquipoValidationException("El Payroll no es válido");
        var type = await Type(V("Tipo_Equipo"));
        var e = new Equipo { Service_Tag = tag, Payroll = payroll, Hostname = UpperText(V("Hostname")), MAC = UpperText(V("MAC")), Tipo_Equipo = type.Nombre_Tipo_Equipo, Tipo_Equipo_Id = type.Id, Id_Proyecto = await Project(V("Proyecto")), Marca = UpperText(V("Marca"))!, Modelo = UpperText(V("Modelo"))!, MQ_Asset = UpperText(V("MQ_Asset")), IMEI = UpperText(V("IMEI")), Location = UpperText(V("Location")), Comments = UpperText(V("Comments")), Accesorios = UpperText(V("Accesorios")), Trace = V("Trace"), Estado = "Disponible", Fecha_Creacion = DateTime.UtcNow };
        ValidateLengths(e);
        var number = Clean(V("Numero_Telefono"));
        if (number != null)
        {
            number = await PhoneNumber(number); await CheckCc(payroll);
            if (!IsCellphoneCategory(type.Categoria)) throw new EquipoValidationException("Solo se pueden asociar números telefónicos a equipos de tipo CELLPHONE.");
        }
        if (new[] { number, V("Account"), V("Apple_ID"), V("Password_apple") }.Any(x => x != null))
        {
            var phone = new Telefono { Service_Tag = tag, Numero_Telefono = number, Account = UpperText(V("Account")), Apple_ID = UpperText(V("Apple_ID")), Password_apple = UpperText(V("Password_apple")), Estado = "Activa" };
            ValidateLengths(phone); db.Telefonos.Add(phone);
        }
        db.Equipos.Add(e);
        Movement(e, "CREACION", $"Equipo agregado: Service Tag: {tag}, Marca: {e.Marca}, Modelo: {e.Modelo}, Hostname: {Py(e.Hostname)}", null, payroll, actor);
        await db.SaveChangesAsync(); return tag;
    }
    public async Task Update(string tag, Dictionary<string, JsonElement> data, string? actor)
    {
        var e = await Find(tag);
        if (new[] { "Service_Tag", "Payroll", "Trace" }.Any(data.ContainsKey)) throw new EquipoValidationException("Service Tag, Payroll y Trace no se pueden editar");
        if (data.ContainsKey("Estado")) throw new EquipoValidationException("El estado solo puede cambiarse mediante una operación de inventario");
        var values = data.ToDictionary(x => x.Key, x => Value(data, x.Key));
        var phone = await db.Telefonos.FindAsync(tag);
        var targetType = values.TryGetValue("Tipo_Equipo", out var requestedType) ? await Type(requestedType) : await TypeFor(e);
        if (values.TryGetValue("Numero_Telefono", out var number) && number != null)
        {
            if (Clean(number) != null)
            {
                if (!IsCellphoneCategory(targetType.Categoria)) throw new EquipoValidationException("Solo se pueden asociar números telefónicos a equipos de tipo CELLPHONE.");
                values["Numero_Telefono"] = await PhoneNumber(number, tag); await CheckCc(e.Payroll);
            }
            else values["Numero_Telefono"] = null;
        }
        else if (values.ContainsKey("Tipo_Equipo") && !string.IsNullOrEmpty(phone?.Numero_Telefono) && !IsCellphoneCategory(targetType.Categoria)) throw new EquipoValidationException("No se puede cambiar a otro tipo un equipo que conserva una línea telefónica.");
        foreach (var key in new[] { "Hostname", "MAC", "Marca", "Modelo", "IMEI", "MQ_Asset", "Accesorios", "Location", "Comments", "Account", "Apple_ID", "Password_apple" })
            if (values.ContainsKey(key)) values[key] = UpperText(values[key]);
        var changes = new List<string>();
        string[] allowed = ["Hostname", "Marca", "Modelo", "MAC", "IMEI", "MQ_Asset", "Accesorios", "Location", "Comments"];
        foreach (var (key, value) in values)
        {
            if (key == "Proyecto") { var id = await Project(value); if (e.Id_Proyecto != id) changes.Add(key); e.Id_Proyecto = id; }
            else if (key == "Tipo_Equipo") { if (e.Tipo_Equipo_Id != targetType.Id) changes.Add(key); e.Tipo_Equipo_Id = targetType.Id; e.Tipo_Equipo = targetType.Nombre_Tipo_Equipo; e.Tipo_EquipoNavigation = targetType; }
            else if (allowed.Contains(key)) { var prop = typeof(Equipo).GetProperty(key)!; if (!Equals(prop.GetValue(e), value)) changes.Add(key); prop.SetValue(e, value); }
        }
        string[] phoneFields = ["Numero_Telefono", "Account", "Apple_ID", "Password_apple"];
        if (phoneFields.Any(values.ContainsKey))
        {
            if (Clean(phone?.Numero_Telefono) != null && !(values.ContainsKey("Numero_Telefono") && Clean(values["Numero_Telefono"]) == null)) await CheckCc(e.Payroll);
            if (phone == null) { phone = new Telefono { Service_Tag = tag, Estado = "Activa" }; db.Telefonos.Add(phone); }
            foreach (var key in phoneFields.Where(values.ContainsKey)) { var prop = typeof(Telefono).GetProperty(key)!; if (!Equals(prop.GetValue(phone), values[key])) changes.Add(key); prop.SetValue(phone, values[key]); }
            ValidateLengths(phone);
        }
        ValidateLengths(e);
        if (changes.Count > 0)
        {
            e.Trace = $"{DateTime.UtcNow:dd-MM-yyyy}  - Actualización: {string.Join(", ", changes)}";
            Movement(e, "ACTUALIZACION", $"Equipo modificado: Service Tag {tag}; {string.Join(", ", changes)}", e.Payroll, e.Payroll, actor);
        }
        await db.SaveChangesAsync();
    }
    public async Task Reassign(string tag, int payroll, string actor)
    {
        var e = await Find(tag, 404);
        if (await IsLoaned(tag))
            throw new EquipoValidationException("Un equipo prestado debe devolverse a stock antes de reasignarlo.", 409);
        if (new[] { "inactivo", "scrap", "donacion", "donación", "donado", "reciclado", "produccion", "producción", "venta", "ventas" }.Contains(e.Estado.Trim().ToLowerInvariant())) throw new EquipoValidationException("No se puede reasignar un equipo fuera de servicio");
        if (e.Payroll == payroll) throw new EquipoValidationException("No puedes reasignar el equipo al mismo empleado");
        var employee = await db.Empleados.FirstOrDefaultAsync(x => x.Payroll == payroll && x.Estado) ?? throw new EquipoValidationException("El empleado destino no existe o está inactivo", 404);
        var phone = await db.Telefonos.FindAsync(tag);
        if (!string.IsNullOrEmpty(phone?.Numero_Telefono)) await CheckCc(payroll);
        var before = e.PayrollNavigation?.Payroll;
        var name = e.PayrollNavigation == null ? "Sin asignar" : Py(e.PayrollNavigation.Full_Name);
        foreach (var card in await db.cartas_responsivas.Where(x => x.service_tag == tag && (x.estado == "SIN_ENVIAR" || x.estado == "ENVIADO" || x.estado == "FIRMADA")).ToListAsync())
        {
            card.estado = "CERRADA";
            Movement(e, "CARTA_CERRADA", $"Cerro Carta {(card.tipo_carta == "COMPARTIDA" ? "Compartida" : "Individual")} - Service tag: {tag} - Hostname: {Py(e.Hostname)} - Payroll: {Py(before)} - Nombre: {name}", before, null, actor);
        }
        e.Payroll = employee.Payroll; e.Estado = "Reasignado";
        e.Trace = $"Reasigno Equipo: {tag} - Hostname: {Py(e.Hostname)} - PrevOw: {Py(before)} PresOw: {payroll}";
        Movement(e, "Reasignación", e.Trace, before, payroll, actor);
        await db.SaveChangesAsync();
    }
    public async Task Lend(string tag, int payroll, string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw new EquipoValidationException("Se requiere una sesión válida.", 401);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var e = await Find(tag, 404);
        if (e.Payroll != null || !string.Equals(e.Estado.Trim(), "Disponible", StringComparison.OrdinalIgnoreCase))
            throw new EquipoValidationException("Solo se pueden prestar equipos disponibles en stock.", 409);
        var employee = await db.Empleados.FirstOrDefaultAsync(x => x.Payroll == payroll && x.Estado)
            ?? throw new EquipoValidationException("El empleado destino no existe o está inactivo", 404);
        var phone = await db.Telefonos.FindAsync(tag);
        if (!string.IsNullOrEmpty(phone?.Numero_Telefono)) await CheckCc(payroll);

        var detail = $"Equipo prestado a {employee.Full_Name ?? "Empleado"} (Payroll {payroll}). Service Tag: {tag}; Hostname: {Py(e.Hostname)}.";
        e.Payroll = payroll;
        e.PayrollNavigation = employee;
        e.Estado = LoanedStorageState;
        e.Trace = string.IsNullOrWhiteSpace(e.Trace) ? $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} · {actor} · {detail}"
            : e.Trace + Environment.NewLine + $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} · {actor} · {detail}";
        Movement(e, "PRESTAMO", detail, null, payroll, actor);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
    public async Task ReturnToStock(string tag, int expectedOwner, string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw new EquipoValidationException("Se requiere una sesión válida.", 401);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var e = await Find(tag, 404);
        if (e.Payroll == null || e.Payroll != expectedOwner)
            throw new EquipoValidationException("La devolución debe realizarse sobre el titular actual. Actualiza el equipo; su asignación cambió.", 409);
        var wasLoaned = await IsLoaned(tag);
        if (new[] { "inactivo", "scrap", "donacion", "donación", "donado", "reciclado", "produccion", "producción", "venta", "ventas" }.Contains(e.Estado.Trim().ToLowerInvariant()))
            throw new EquipoValidationException("No se puede devolver a stock un equipo fuera de servicio.", 409);
        if (await db.Scraps.AnyAsync(x => x.Service_Tag == tag) || await db.Donaciones.AnyAsync(x => x.Service_Tag == tag)
            || await db.Produccions.AnyAsync(x => x.Service_Tag == tag) || await db.Ventas.AnyAsync(x => x.Service_Tag == tag))
            throw new EquipoValidationException("El equipo tiene un proceso de salida registrado. Debe resolverse antes de regresar a stock.", 409);
        if (!string.IsNullOrWhiteSpace((await db.Telefonos.FindAsync(tag))?.Numero_Telefono))
            throw new EquipoValidationException("Transfiere o retira la línea telefónica antes de devolver el equipo a stock.", 409);
        var cards = await db.cartas_responsivas.Where(c => c.service_tag == tag && c.estado != "CERRADA").ToListAsync();
        foreach (var card in cards)
        {
            System.Text.Json.Nodes.JsonObject? snapshot;
            try { snapshot = System.Text.Json.Nodes.JsonNode.Parse(card.datos_json ?? "{}") as System.Text.Json.Nodes.JsonObject; }
            catch (JsonException) { throw new EquipoValidationException($"Revisa los datos de la carta #{card.id} antes de devolver el equipo.", 409); }
            if (snapshot?["participantes"] is System.Text.Json.Nodes.JsonArray participants
                && participants.OfType<System.Text.Json.Nodes.JsonObject>().Any(p => CartasService.S(p["estado"]) == "ENVIANDO"))
                throw new EquipoValidationException("Hay un envío de carta en curso. Verifica su resultado antes de devolver el equipo.", 409);
            card.estado = "CERRADA";
            Movement(e, "CARTA_CERRADA", $"Carta #{card.id} cerrada por regreso a stock del equipo {tag}; titular: {expectedOwner}. Se conserva el historial y los PDF.", expectedOwner, null, actor);
        }
        var detail = wasLoaned
            ? $"Equipo devuelto de préstamo a Disponible. Service Tag: {tag}; Hostname: {Py(e.Hostname)}; Marca: {e.Marca}; Modelo: {e.Modelo}; Empleado que devuelve: {expectedOwner}; Cartas cerradas: {cards.Count}."
            : $"Equipo regresado a Disponible. Service Tag: {tag}; Hostname: {Py(e.Hostname)}; Marca: {e.Marca}; Modelo: {e.Modelo}; Titular anterior: {expectedOwner}; Cartas cerradas: {cards.Count}.";
        e.Payroll = null;
        e.PayrollNavigation = null;
        e.Estado = "Disponible";
        e.Trace = string.IsNullOrWhiteSpace(e.Trace) ? detail : e.Trace + Environment.NewLine + $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} · {actor} · {detail}";
        Movement(e, wasLoaned ? "DEVOLUCION_PRESTAMO" : "REGRESO_STOCK", detail, expectedOwner, null, actor);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { throw new EquipoValidationException("La asignación o una carta cambió. Actualiza antes de intentar la devolución.", 409); }
        await transaction.CommitAsync();
    }
    public async Task Activate(string tag, string? actor)
    {
        var e = await Find(tag);
        if (e.Estado.Trim().ToLowerInvariant() != "inactivo") throw new EquipoValidationException("Solo se pueden reactivar equipos inactivos");
        if (await db.Scraps.AnyAsync(x => x.Service_Tag == tag)) throw new EquipoValidationException("Un equipo enviado a Scrap no puede reactivarse");
        if (await db.Donaciones.AnyAsync(x => x.Service_Tag == tag)) throw new EquipoValidationException("Un equipo enviado a Donación no puede reactivarse");
        if (await db.Produccions.AnyAsync(x => x.Service_Tag == tag)) throw new EquipoValidationException("Un equipo enviado a Producción no puede reactivarse");
        if (await db.Ventas.AnyAsync(x => x.Service_Tag == tag)) throw new EquipoValidationException("Un equipo enviado a Ventas no puede reactivarse");
        if (!string.IsNullOrEmpty((await db.Telefonos.FindAsync(tag))?.Numero_Telefono)) throw new EquipoValidationException("No se puede reactivar el equipo mientras conserve una línea telefónica. Transfiere o elimina la línea primero.");
        var before = e.Payroll; e.Payroll = null; e.Estado = "Disponible"; e.Trace = $"{DateTime.UtcNow:yyyy-MM-dd} - Equipo reactivado";
        Movement(e, "REACTIVACION", "Equipo reactivado y devuelto a inventario", before, null, actor);
        await db.SaveChangesAsync();
    }
    public async Task Delete(string tag)
    {
        var e = await Find(tag, 404);
        if (await IsLoaned(tag))
            throw new EquipoValidationException("Devuelve el equipo prestado a stock antes de darlo de baja.", 409);
        var phone = await db.Telefonos.FindAsync(tag);
        if (HasActiveLine(phone))
            throw new EquipoValidationException("No se puede eliminar el equipo mientras tenga una línea activa. Suspende o transfiere la línea primero.", 404);
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (phone != null)
        {
            db.Telefonos.Remove(phone);
            await db.SaveChangesAsync();
        }
        Movement(e, "BAJA", "Equipo eliminado", e.Payroll, null, null);
        db.Equipos.Remove(e);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
    public async Task<object[]> Dtos(IEnumerable<Equipo> equipment)
    {
        var rows = equipment.ToArray(); var tags = rows.Select(x => x.Service_Tag).ToArray();
        var phones = await db.Telefonos.AsNoTracking().Where(x => tags.Contains(x.Service_Tag)).ToDictionaryAsync(x => x.Service_Tag);
        return rows.Select(e => {
            var dto = new Dictionary<string, object?>();
            foreach (var key in new[] { "Service_Tag", "Payroll", "Hostname", "Marca", "Modelo", "Tipo_Equipo", "Tipo_Equipo_Id", "Id_Proyecto", "MQ_Asset", "IMEI", "Location", "Accesorios", "Trace", "Comments", "Estado", "MAC" }) dto[key] = typeof(Equipo).GetProperty(key)!.GetValue(e);
            dto["Tipo_Equipo_Categoria"] = e.Tipo_EquipoNavigation?.Categoria;
            dto["Proyecto"] = e.Id_ProyectoNavigation?.Nombre_Proyecto;
            dto["Empleado"] = e.PayrollNavigation == null ? null : new Dictionary<string, object?> { ["Payroll"] = e.PayrollNavigation.Payroll, ["Full_Name"] = e.PayrollNavigation.Full_Name, ["Foto_URL"] = e.PayrollNavigation.Foto_URL };
            if (phones.TryGetValue(e.Service_Tag, out var phone)) foreach (var key in new[] { "Numero_Telefono", "Account", "Apple_ID", "Password_apple", "Total_cuenta" }) dto[key] = typeof(Telefono).GetProperty(key)!.GetValue(phone);
            return (object)dto;
        }).ToArray();
    }
}
