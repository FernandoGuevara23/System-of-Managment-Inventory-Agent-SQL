using System.Globalization;
using System.Text;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed partial class EquiposExcel
{
    public sealed record TypeSelection(string origen, int tipo_id);
    public sealed record CatalogType(int id, string nombre, string categoria);
    public sealed record TypeReview(string clave, string tipo, string categoria_excel, string? categoria_catalogo,
        int cantidad, int[] filas, string accion, string detalle, int? seleccion_id, string? tipo_destino, string? categoria_destino);
    public sealed record EquipmentReview(int fila, string clave_tipo, string? service_tag, string? hostname,
        string categoria, string tipo, int? payroll, string? payroll_excel, string? empleado, string estado,
        bool validado, string? observacion, bool existente, bool payroll_no_encontrado, bool omitido);
    public sealed record ImportReview(int equipos, int nuevos_tipos, bool puede_confirmar, TypeReview[] tipos, string[] errores,
        string[] advertencias, CatalogType[] catalogo, EquipmentReview[] detalle_equipos);
    public sealed record ImportResult(bool success, bool confirmado, int cantidad, ImportReview data);
    private sealed record PreparedImport(ImportReview Review, List<Catalogos_Tipos_Equipo> NewTypes, List<(Equipo Equipment, Telefono Phone)> Records);

    public async Task<ImportReview> Preview(Stream stream, CancellationToken token = default, TypeSelection[]? selections = null, bool incluirPayrollInexistente = false)
        => (await Prepare(stream, token, selections, incluirPayrollInexistente)).Review;

    public async Task<ImportResult> Confirm(Stream stream, string? actor, CancellationToken token = default, TypeSelection[]? selections = null, bool incluirPayrollInexistente = false)
    {

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        var prepared = await Prepare(stream, token, selections, incluirPayrollInexistente);
        if (!prepared.Review.puede_confirmar) return new(false, false, 0, prepared.Review);
        foreach (var type in prepared.Records.Select(r => r.Equipment.Tipo_EquipoNavigation!).Where(t => t.Id != 0).Distinct())
            db.Catalogos_Tipos_Equipos.Attach(type);
        var usedTypes = prepared.NewTypes.Where(type => prepared.Records.Any(record => ReferenceEquals(record.Equipment.Tipo_EquipoNavigation, type))).ToArray();
        if (usedTypes.Length > 0)
            await modelosTiposVisibilidad.EnsureInitializedAsync(prepared.Review.catalogo
                .Where(type => !string.Equals(type.categoria, "CELLPHONE", StringComparison.OrdinalIgnoreCase))
                .Select(type => type.id), token);
        db.Catalogos_Tipos_Equipos.AddRange(usedTypes);
        foreach (var (entity, phone) in prepared.Records)
        {
            db.Equipos.Add(entity);
            if (EquiposService.IsCellphoneCategory(entity.Tipo_EquipoNavigation?.Categoria)
                && new[] { phone.Numero_Telefono, phone.Account, phone.Apple_ID, phone.Password_apple }.Any(x => x != null)) db.Telefonos.Add(phone);
            equipment.Movement(entity, "CREACION", $"Equipo agregado desde Excel: Service Tag: {entity.Service_Tag}, Marca: {entity.Marca}, Modelo: {entity.Modelo}, Hostname: {entity.Hostname ?? "None"}, MAC: {entity.MAC ?? "None"}", null, entity.Payroll, actor);
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(true, true, prepared.Records.Count, prepared.Review);
    }

    public async Task<int> Import(Stream stream, string? actor)
    {
        var result = await Confirm(stream, actor);
        if (!result.success) throw new EquipoValidationException(string.Join(" ", result.data.errores));
        return result.cantidad;
    }

    private async Task<PreparedImport> Prepare(Stream stream, CancellationToken token, TypeSelection[]? selections, bool incluirPayrollInexistente)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = ExcelReaderFactory.CreateReader(stream, new ExcelReaderConfiguration { LeaveOpen = true });
        var columns = new Dictionary<string, int>();
        if (reader.Read()) for (var i = 0; i < reader.FieldCount; i++)
            if (reader.GetValue(i) is { } v)
            {
                var key = Key(Text(v)!);
                if (!columns.TryAdd(key, i)) throw new EquipoValidationException($"El encabezado {Text(v)} está repetido.");
            }
        var required = new (string Name, string[] Aliases)[] {
            ("Categoria", ["categoria", "categoría", "category"]),
            ("DeviceType", ["devicetype", "device_type", "tipo_equipo"]),
            ("serviceTag", ["servicetag", "service_tag"]), ("brand", ["brand", "marca"]), ("model", ["model", "modelo"])
        };
        var missing = required.Where(x => !x.Aliases.Any(columns.ContainsKey)).Select(x => x.Name).ToArray();
        if (missing.Length > 0) throw new EquipoValidationException("Faltan columnas requeridas: " + string.Join(", ", missing));
        foreach (var field in required)
            if (field.Aliases.Count(columns.ContainsKey) > 1) throw new EquipoValidationException($"Hay varias columnas para {field.Name}. Conserva solo una.");
        var rows = new List<(int Number, object?[] Values)>();
        var number = 1;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested(); number++;
            var row = Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue).ToArray();
            if (row.All(v => string.IsNullOrWhiteSpace(Text(v)))) continue;
            if (rows.Count >= 10000) throw new EquipoValidationException("El archivo admite hasta 10 000 equipos por carga.");
            rows.Add((number, row));
        }
        if (rows.Count == 0) throw new EquipoValidationException("La hoja de equipos no contiene registros.");
        object? Cell(object?[] row, params string[] aliases)
        {
            foreach (var name in aliases)
                if (columns.TryGetValue(name, out var col) && row[col] is { } value && !Missing.Contains(Text(value)!.Trim())) return value;
            return null;
        }
        string? Value(object?[] row, params string[] aliases) => Text(Cell(row, aliases))?.Trim();
        var sourceTags = rows.Select(row => (row.Number, Tag: UpperText(Value(row.Values, "service_tag", "servicetag"))))
            .Where(row => row.Tag != null).ToArray();
        var existingByTag = new Dictionary<string, Equipo>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in sourceTags.Select(row => row.Tag!).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(500))
        {
            var existing = await db.Equipos.AsNoTracking()
                .Include(e => e.Tipo_EquipoNavigation).Include(e => e.PayrollNavigation)
                .Where(e => batch.Contains(e.Service_Tag.Trim().ToUpper()))
                .OrderBy(e => e.Service_Tag).ToListAsync(token);
            foreach (var equipment in existing) existingByTag.TryAdd(equipment.Service_Tag.Trim(), equipment);
        }
        var existingEquipmentRows = sourceTags.Where(row => existingByTag.ContainsKey(row.Tag!))
            .ToDictionary(row => row.Number, row => existingByTag[row.Tag!]);
        var importRows = rows.Where(row => !existingEquipmentRows.ContainsKey(row.Number)).ToArray();
        string Category(object?[] row) => UpperText(Value(row, "categoria", "categoría", "category")) ?? "";
        string TypeName(object?[] row) => Value(row, "tipo_equipo", "devicetype", "device_type") ?? "";
        
        var catalogRows = await db.Catalogos_Tipos_Equipos.AsNoTracking().ToListAsync(token);
        var catalog = catalogRows.GroupBy(t => TypeKey(t.Nombre_Tipo_Equipo)).ToDictionary(g => g.Key, g => g.ToArray());
        var catalogById = catalogRows.ToDictionary(t => t.Id);
        var catalogOptions = catalogRows.OrderBy(t => t.Nombre_Tipo_Equipo, StringComparer.OrdinalIgnoreCase)
            .Select(t => new CatalogType(t.Id, t.Nombre_Tipo_Equipo, UpperText(t.Categoria) ?? "")).ToArray();
        var groups = importRows.GroupBy(row => TypeKey(TypeName(row.Values))).ToArray();
        var groupKeys = groups.Select(g => g.Key).ToHashSet();
        var overrides = new Dictionary<string, int>();
        if (selections?.Length > 10000) throw new EquipoValidationException("Hay demasiadas selecciones de tipos.");
        foreach (var selection in selections ?? [])
        {
            if (selection == null || selection.origen == null || selection.origen.Length > 500 || selection.tipo_id <= 0)
                throw new EquipoValidationException("La selección de tipo no es válida.");
            var key = TypeKey(selection.origen);
            if (!groupKeys.Contains(key) || !overrides.TryAdd(key, selection.tipo_id))
                throw new EquipoValidationException("La selección no corresponde a un grupo único del archivo. Revisa nuevamente.");
        }
        var resolved = new Dictionary<string, Catalogos_Tipos_Equipo>();
        var newTypes = new List<Catalogos_Tipos_Equipo>();
        var reviews = new List<TypeReview>();
        var errors = new List<string>();
        var totalErrors = 0;
        void AddError(string error)
        {
            totalErrors++;
            if (totalErrors <= 200) errors.Add(error);
            else if (totalErrors == 201) errors.Add("Se muestran los primeros 200 errores; las demás filas con error también se omitirán.");
        }
        var warnings = new List<string>();
        foreach (var (rowNumber, existing) in existingEquipmentRows)
            warnings.Add($"Fila {rowNumber}: Service Tag {existing.Service_Tag} ya existe; se mostrará el registro actual y no se modificará.");
        foreach (var group in groups)
        {
            var name = string.Join(" ", TypeName(group.First().Values).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var categories = group.Select(row => Category(row.Values)).Distinct().ToArray();
            var entries = catalog.GetValueOrDefault(group.Key) ?? [];
            var existingCategory = entries.Length == 1 ? UpperText(entries[0].Categoria) : null;
            var selected = overrides.TryGetValue(group.Key, out var selectedId);
            Catalogos_Tipos_Equipo? type = null;
            string? conflict;
            if (selected)
            {
            
                type = catalogById.GetValueOrDefault(selectedId);
                var targetCategory = UpperText(type?.Categoria);
                conflict = type == null ? "El tipo seleccionado ya no existe. Elige otro tipo del catálogo."
                    : targetCategory is not "EQUIPMENT" and not "CELLPHONE" ? "El tipo seleccionado no tiene una categoría válida. Elige otro tipo."
                    : null;
            }
            else conflict = name == "" ? "Falta DeviceType. Captura el tipo o selecciona uno del catálogo."
                : categories.Any(c => c != "EQUIPMENT" && c != "CELLPHONE") ? "Categoria debe ser EQUIPMENT o CELLPHONE en todas las filas."
                : categories.Length != 1 ? "El mismo DeviceType tiene categorías distintas en el Excel. Usa una sola categoría por tipo."
                : entries.Length > 1 ? "El catálogo tiene varios tipos con el mismo nombre normalizado. Revisa el catálogo."
                : entries.Length == 1 && existingCategory != categories[0] ? "La categoría del Excel no coincide con el catálogo. Selecciona el tipo correcto para este grupo."
                : null;
            if (conflict == null)
            {
                type ??= entries.FirstOrDefault() ?? new Catalogos_Tipos_Equipo { Nombre_Tipo_Equipo = name, Categoria = categories[0] };
                try { equipment.ValidateLengths(type); }
                catch (EquipoValidationException ex) { conflict = ex.Message; }
                if (conflict == null) { resolved.Add(group.Key, type); if (!selected && entries.Length == 0) newTypes.Add(type); }
            }
            reviews.Add(new(group.Key, name, string.Join(" / ", categories.Select(c => c == "" ? "Sin categoría" : c)), existingCategory,
                group.Count(), group.Select(row => row.Number).ToArray(), conflict != null ? "CONFLICTO" : selected ? "SELECCIONADO" : entries.Length == 0 ? "NUEVO" : "EXISTENTE",
                conflict ?? (selected ? $"Se aplicarán {type!.Nombre_Tipo_Equipo} y la categoría {UpperText(type.Categoria)} a las {group.Count()} filas del grupo."
                    : entries.Length == 0 ? "No existe aún: se creará automáticamente al confirmar." : "Coincide con el catálogo; se conserva sin cambios."),
                selected ? selectedId : null, conflict == null ? type!.Nombre_Tipo_Equipo : null, conflict == null ? UpperText(type!.Categoria) : null));
            if (conflict != null)
                foreach (var row in group) AddError($"Fila {row.Number}: Tipo {name}: {conflict}");
        }
   
        var payrolls = new Dictionary<int, int?>();
        var payrollErrors = new Dictionary<int, string>();
        foreach (var (rowNumber, row) in importRows)
        {
            int? payroll = null;
            if (Cell(row, "payroll", "id_payroll") is { } raw && !string.IsNullOrWhiteSpace(Text(raw)))
            {
                try { payroll = raw is double d && d == Math.Truncate(d) ? checked((int)d)
                    : raw is not double and not bool ? int.Parse(Text(raw)!.Trim(), CultureInfo.InvariantCulture) : throw new FormatException(); }
                catch (Exception ex) when (ex is FormatException or OverflowException) { payrollErrors[rowNumber] = "Payroll no válido; captura un entero."; }
            }
            payrolls[rowNumber] = payroll;
        }
        var employeeNames = new Dictionary<int, string?>();
        foreach (var batch in payrolls.Values.Where(p => p.HasValue).Select(p => p!.Value).Distinct().Chunk(1000))
        {
            var employees = await db.Empleados.AsNoTracking().Where(e => batch.Contains(e.Payroll))
                .Select(e => new { e.Payroll, e.Full_Name }).ToListAsync(token);
            foreach (var employee in employees) employeeNames.Add(employee.Payroll, employee.Full_Name);
        }
        var missingEmployeePayrolls = new HashSet<int>();
        foreach (var (rowNumber, _) in importRows)
        {
            if (payrolls[rowNumber] is not int id || employeeNames.ContainsKey(id)) continue;
            missingEmployeePayrolls.Add(rowNumber);
            payrolls[rowNumber] = null;
            warnings.Add(incluirPayrollInexistente
                ? $"Fila {rowNumber}: Payroll {id} no existe; el equipo se importará como Disponible si no tiene otros errores."
                : $"Fila {rowNumber}: Payroll {id} no existe; el equipo se omitirá salvo que elijas agregarlo como Disponible.");
        }
        var details = new Dictionary<int, EquipmentReview>();
        foreach (var (rowNumber, existing) in existingEquipmentRows)
        {
            var status = existing.Estado;
            details.Add(rowNumber, new(rowNumber, TypeKey(existing.Tipo_Equipo), existing.Service_Tag, existing.Hostname,
                UpperText(existing.Tipo_EquipoNavigation?.Categoria) ?? "", existing.Tipo_Equipo, existing.Payroll,
                existing.Payroll?.ToString(CultureInfo.InvariantCulture), existing.PayrollNavigation?.Full_Name, status,
                true, "Ya existe en inventario; no se modificará.", true, false, false));
        }
        foreach (var (rowNumber, row) in importRows)
        {
            var key = TypeKey(TypeName(row));
            var type = resolved.GetValueOrDefault(key);
            var payroll = payrolls[rowNumber];
            var category = UpperText(type?.Categoria) ?? Category(row);
            var hostname = EquiposService.IsCellphoneCategory(category) ? null : UpperText(Value(row, "hostname"));
            var payrollMissing = missingEmployeePayrolls.Contains(rowNumber);
            var typeConflict = type == null ? reviews.FirstOrDefault(review => review.clave == key)?.detalle : null;
            if (typeConflict != null) details.Add(rowNumber, new(rowNumber, key, UpperText(Value(row, "service_tag", "servicetag")), hostname,
                category, TypeName(row), payroll, Value(row, "payroll", "id_payroll"), null,
                "Por revisar", false, typeConflict, false, payrollMissing, false));
            else
            {
            var assignment = payrollErrors.ContainsKey(rowNumber) ? "Por revisar"
                : payrollMissing ? (incluirPayrollInexistente ? "Disponible" : "Omitido")
                : string.Equals(Value(row, "estado"), "Inactivo", StringComparison.OrdinalIgnoreCase) ? "Inactivo"
                : payroll.HasValue ? "Asignado" : "Disponible";
            details.Add(rowNumber, new(rowNumber, key, UpperText(Value(row, "service_tag", "servicetag")), hostname,
                category, type?.Nombre_Tipo_Equipo ?? TypeName(row), payroll,
                Value(row, "payroll", "id_payroll"), payroll.HasValue ? employeeNames.GetValueOrDefault(payroll.Value) : null,
                assignment, false, payrollErrors.GetValueOrDefault(rowNumber) ?? "Pendiente de validar.", false, payrollMissing, false));
            }
        }
        var records = new List<(Equipo Equipment, Telefono Phone)>();
        PreparedImport Result() => new(new(rows.Count, newTypes.Count(type => records.Any(record => ReferenceEquals(record.Equipment.Tipo_EquipoNavigation, type))),
            records.Count > 0 || existingEquipmentRows.Count > 0 || details.Values.Any(detail => detail.omitido),
            reviews.OrderBy(r => r.accion == "CONFLICTO" ? 0 : 1).ThenBy(r => r.tipo, StringComparer.OrdinalIgnoreCase).ToArray(),
            errors.ToArray(), warnings.ToArray(), catalogOptions, rows.Select(row => details[row.Number]).ToArray()), newTypes, records);

        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var importableRows = importRows.Where(row => resolved.ContainsKey(TypeKey(TypeName(row.Values)))).ToArray();
        var hostRows = importableRows.Select(row =>
        {
            var type = resolved[TypeKey(TypeName(row.Values))];
            var host = EquiposService.IsCellphoneCategory(type.Categoria) ? null : UpperText(Value(row.Values, "hostname"));
            return (row.Number, Host: host);
        }).Where(x => x.Host != null).ToArray();
        var duplicateHostGroups = hostRows.GroupBy(x => x.Host!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).ToArray();
        var duplicateHosts = duplicateHostGroups.SelectMany(group => group.Select(row => row.Number)).ToHashSet();
        var existingHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctHosts = hostRows.Select(x => x.Host!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var batch in distinctHosts.Chunk(500))
        {
            var existing = await db.Equipos.AsNoTracking()
                .Where(e => e.Hostname != null && batch.Contains(e.Hostname.Trim().ToUpper()))
                .Select(e => e.Hostname!).ToListAsync(token);
            foreach (var hostname in existing) existingHosts.Add(hostname.Trim());
        }
        var hostnamesInInventory = hostRows.Where(row => existingHosts.Contains(row.Host!))
            .Select(row => row.Host!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in duplicateHostGroups.Where(group => !hostnamesInInventory.Contains(group.Key)))
        {
            var rowNumbers = group.Select(row => row.Number).ToArray();
            warnings.Add($"Hostname {group.Key} repetido dentro del archivo; se importará como NULL en las filas {string.Join(", ", rowNumbers)}.");
            foreach (var rowNumber in rowNumbers)
                details[rowNumber] = details[rowNumber] with { hostname = null, observacion = "Hostname repetido; se importará como NULL." };
        }
        var internalDuplicateHosts = duplicateHosts.Where(rowNumber =>
            !hostnamesInInventory.Contains(hostRows.First(row => row.Number == rowNumber).Host!)).ToHashSet();
        var numbers = new HashSet<string>();
        foreach (var (rowNumber, row) in importableRows)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string? S(params string[] names) => Value(row, names);
                var tag = UpperText(S("service_tag", "servicetag")); var brand = UpperText(S("brand", "marca")); var model = UpperText(S("model", "modelo"));
                var empty = new[] { ("serviceTag", tag), ("brand", brand), ("model", model) }.Where(x => string.IsNullOrWhiteSpace(x.Item2)).Select(x => x.Item1);
                if (empty.Any()) throw new EquipoValidationException("Completa " + string.Join(", ", empty) + ".");
                if (!tags.Add(tag!)) throw new EquipoValidationException($"Service Tag repetido en el archivo: {tag}.");
                await equipment.CheckTag(tag!);
                var type = resolved[TypeKey(TypeName(row))];
                var originalHost = EquiposService.IsCellphoneCategory(type.Categoria) ? null : UpperText(S("hostname"));
                if (originalHost != null && hostnamesInInventory.Contains(originalHost))
                    throw new EquipoValidationException($"Hostname ya existe en el inventario: {originalHost}.");
                var host = internalDuplicateHosts.Contains(rowNumber) ? null : originalHost;
                var mac = UpperText(S("mac", "mac_address"));
                if (payrollErrors.TryGetValue(rowNumber, out var payrollError)) throw new EquipoValidationException(payrollError);
                var payroll = payrolls[rowNumber];
                var missingEmployee = missingEmployeePayrolls.Contains(rowNumber);
                var entity = new Equipo { Service_Tag = tag!, Hostname = host, MAC = mac, Payroll = payroll, Tipo_Equipo = type.Nombre_Tipo_Equipo,
                    Tipo_Equipo_Id = type.Id == 0 ? null : type.Id, Tipo_EquipoNavigation = type, Marca = brand!, Modelo = model!, IMEI = UpperText(S("imei")),
                    MQ_Asset = UpperText(S("mqasset", "mq_asset", "asset")), Accesorios = UpperText(S("accesorios")), Location = UpperText(S("location", "ubicacion")),
                    Comments = UpperText(S("comments", "comentarios")), Estado = missingEmployee ? "Disponible" : (S("estado") ?? "Disponible").Trim(), Trace = S("trace"), Fecha_Creacion = DateTime.UtcNow };
                if (!new[] { "Disponible", "Inactivo", "Reasignado" }.Contains(entity.Estado)) throw new EquipoValidationException("Estado no válido.");
                equipment.ValidateLengths(entity);
                var phone = new Telefono { Service_Tag = tag!, Numero_Telefono = S("numero_telefono", "telefono"), Account = UpperText(S("account")),
                    Apple_ID = UpperText(S("apple_id")), Password_apple = UpperText(S("password_apple")), Estado = "Activa" };
                var hasPhoneDetails = new[] { phone.Numero_Telefono, phone.Account, phone.Apple_ID, phone.Password_apple }.Any(v => !string.IsNullOrWhiteSpace(v));
                if (hasPhoneDetails && !EquiposService.IsCellphoneCategory(type.Categoria)) throw new EquipoValidationException("Los datos de teléfono requieren Categoria CELLPHONE.");
                if (!string.IsNullOrWhiteSpace(phone.Numero_Telefono))
                {
                    phone.Numero_Telefono = await equipment.PhoneNumber(phone.Numero_Telefono);
                    if (!numbers.Add(phone.Numero_Telefono)) throw new EquipoValidationException("Número de teléfono repetido en el archivo.");
                    if (!missingEmployee) await equipment.CheckCc(payroll);
                }
                equipment.ValidateLengths(phone);
                if (missingEmployee && !incluirPayrollInexistente)
                {
                    details[rowNumber] = details[rowNumber] with { estado = "Omitido", validado = true,
                        observacion = "Payroll no encontrado; se omitirá por la opción seleccionada.", omitido = true };
                    continue;
                }
                records.Add((entity, phone));
  
                details[rowNumber] = details[rowNumber] with { validado = true,
                    observacion = internalDuplicateHosts.Contains(rowNumber) ? "Hostname repetido; se importará como NULL." : null };
            }
            catch (EquipoValidationException ex)
            {
                details[rowNumber] = details[rowNumber] with { estado = "Por revisar", validado = false, observacion = ex.Message, omitido = false };
                AddError($"Fila {rowNumber}: {ex.Message}");
            }
        }
        return Result();
    }
}
