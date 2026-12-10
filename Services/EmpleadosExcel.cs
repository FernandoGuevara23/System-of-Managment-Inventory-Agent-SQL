using System.Globalization;
using System.Text;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed class EmpleadosExcel(InventarioDbContext db, EmpleadosService employees)
{
    private static readonly string[][] Required = [
        ["Número de Empleado", "Payroll"], ["Nombre", "Full_Name"],
        ["Deparment", "Departament", "Department", "Departamento"], ["Puesto", "Position"] ];

    private static readonly HashSet<string> MissingValues = ["", "#N/A", "#N/A N/A", "#NA", "-1.#IND", "-1.#QNAN", "-NaN", "-nan", "1.#IND", "1.#QNAN", "<NA>", "N/A", "NA", "NULL", "NaN", "None", "n/a", "nan", "null"];
    private static object? Clean(object? value)
    {
        if (value is null or DBNull) return null;
        if (value is string text) return MissingValues.Contains(text.Trim()) || text.Trim().Length == 0 ? null : text.Trim();
        return value;
    }
    private static string? Text(object? value) => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    private static int Integer(object value, string name)
    {
        try
        {
            return value switch {
                double n => n == Math.Truncate(n) ? checked((int)n) : throw new FormatException(), float n => n == Math.Truncate(n) ? checked((int)n) : throw new FormatException(),
                decimal n => n == Math.Truncate(n) ? checked((int)n) : throw new FormatException(), bool b => b ? 1 : 0,
                _ => int.Parse(Text(value)!, NumberStyles.Integer, CultureInfo.InvariantCulture) };
        }
        catch (Exception e) when (e is OverflowException or FormatException)
        { throw new EmpleadoValidationException($"{name} debe ser un número válido"); }
    }
    private static bool State(object? value, bool fallback)
    {
        if (value is null) return fallback;
        if (value is string text) return text.ToLowerInvariant() switch {
            "activo" or "activa" or "true" or "1" or "si" or "sí" => true,
            "inactivo" or "inactiva" or "false" or "0" or "no" => false, _ => text.Length > 0 };
        if (value is bool boolean) return boolean;
        return Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
    }

    private static string Normalize(string value) => string.Join(" ", value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public sealed record PreviewRow(int fila, int? payroll, string? nombre, string? usuario,
        string? departamento, string? manager, string accion, string? error);
    public sealed record DepartmentPreview(string departamento, string? managerActual, string? managerPropuesto,
        string[] managers, bool requiereSeleccion, string accion, string referenciaActual,
        string? referenciaPropuesta, bool referenciaEditable);
    public sealed record Preview(List<PreviewRow> filas, string[] departamentosNuevos, int nuevos, int actualizados,
        int sinCambios, int errores, List<DepartmentPreview> departamentos);
    public sealed record DepartmentSaved(int id, string departamento, string[] managers, string managerAsignado);
    public sealed record ImportResult(int procesados, int nuevos, int actualizados, int departamentosNuevos,
        int empleadosConManager, int referenciasGuardadas, DepartmentSaved[] departamentos);
    private sealed record Plan(Preview Preview, List<(Empleado Candidate, Empleado? Original, Catalogos_Departamento? Department)> Changes,
        List<Catalogos_Departamento> Departments, Dictionary<Catalogos_Departamento, string> ReferenceChanges);
    private sealed record EmployeeValues(int Payroll, int? DepartmentId, string? Department, string? Manager);
    private static EmployeeValues Values(Empleado employee) => new(employee.Payroll, employee.Departamento_Id, employee.Departament, employee.Manager);

    private static Catalogos_Departamento? DepartmentFor(EmployeeValues employee,
        IReadOnlyDictionary<int, Catalogos_Departamento> byId, IReadOnlyDictionary<string, Catalogos_Departamento> byName)
    {
        if (employee.DepartmentId is int id) return byId.GetValueOrDefault(id);
        return string.IsNullOrWhiteSpace(employee.Department) ? null : byName.GetValueOrDefault(Normalize(employee.Department));
    }

    private static Dictionary<Catalogos_Departamento, string[]> ManagersByDepartment(IEnumerable<EmployeeValues> employees,
        IReadOnlyDictionary<int, Catalogos_Departamento> byId, IReadOnlyDictionary<string, Catalogos_Departamento> byName)
    {
        var result = new Dictionary<Catalogos_Departamento, SortedSet<string>>();
        foreach (var employee in employees)
        {
            if (string.IsNullOrWhiteSpace(employee.Manager) || DepartmentFor(employee, byId, byName) is not { } department) continue;
            if (!result.TryGetValue(department, out var managers))
                result[department] = managers = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            // Normalize only the display/grouping key, never the employee's stored value.
            managers.Add(string.Join(" ", employee.Manager.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        }
        return result.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray());
    }

    private async Task<Plan> ReadAsync(Stream stream, IReadOnlyDictionary<string, string>? managerChoices = null)
    {
        var choices = new Dictionary<string, string>();
        foreach (var (department, manager) in managerChoices ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(department) || string.IsNullOrWhiteSpace(manager)
                || !choices.TryAdd(Normalize(department), manager))
                throw new EmpleadoReferenceValidationException("Las referencias de departamentos contienen valores vacíos o repetidos. Revisa la vista previa.");
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = ExcelReaderFactory.CreateReader(stream, new ExcelReaderConfiguration { LeaveOpen = true });
        var columns = new Dictionary<string, int>();
        if (reader.Read())
            for (var i = 0; i < reader.FieldCount; i++)
                if (Text(reader.GetValue(i)) is { } header && !string.IsNullOrWhiteSpace(header))
                    if (!columns.TryAdd(Normalize(header), i))
                        throw new EmpleadoValidationException($"Columna repetida: {header}");
        var missing = Required.Where(group => !group.Any(k => columns.ContainsKey(Normalize(k)))).Select(group => group[0]).ToArray();
        if (missing.Length > 0) throw new EmpleadoValidationException("Formato inválido. Faltan las siguientes columnas: " + string.Join(", ", missing));
        object? Get(params string[] keys)
        {
            foreach (var key in keys)
                if (columns.TryGetValue(Normalize(key), out var index) && Clean(reader.GetValue(index)) is { } value) return value;
            return null;
        }
        string? OriginalText(params string[] keys)
        {
            foreach (var key in keys)
                if (columns.TryGetValue(Normalize(key), out var index) && Clean(reader.GetValue(index)) is not null)
                    return Text(reader.GetValue(index));
            return null;
        }
        var departmentEntities = await db.Catalogos_Departamentos.AsTracking().ToListAsync();
        var departmentsById = departmentEntities.ToDictionary(d => d.Id);
        var departments = departmentEntities.GroupBy(d => Normalize(d.Nombre_Departamento)).ToDictionary(g => g.Key, g => g.First());
        var existing = await db.Empleados.AsTracking().ToDictionaryAsync(e => e.Payroll);
        var originalManagers = ManagersByDepartment(existing.Values.Select(Values), departmentsById, departments);
        var projected = new Dictionary<int, Empleado>(existing);
        var changes = new List<(Empleado, Empleado?, Catalogos_Departamento?)>();
        var rows = new List<PreviewRow>();
        var seen = new HashSet<int>();
        var newDepartments = new HashSet<string>();
        var affectedDepartments = new HashSet<Catalogos_Departamento>();
        var referenceDepartments = new HashSet<Catalogos_Departamento>();
        var row = 1;
        while (reader.Read())
        {
            row++;
            if (Enumerable.Range(0, reader.FieldCount).All(i => Clean(reader.GetValue(i)) is null)) continue;
            int? payroll = null;
            var rawName = Text(Get("Nombre", "Full_Name"));
            var name = rawName is null ? null : Normalize(rawName);
            var department = OriginalText("Deparment", "Departament", "Department", "Departamento");
            var manager = OriginalText("Manager");
            var username = Text(Get("User Name", "User_Name"));
            try
            {
                payroll = Integer(Get("Número de Empleado", "Payroll") ?? throw new EmpleadoValidationException("Falta número de empleado"), "Payroll");
                if (payroll < 0) throw new EmpleadoValidationException("Payroll no puede ser negativo");
                if (!seen.Add(payroll.Value)) throw new EmpleadoValidationException("Número de empleado repetido en el archivo");
                if (name is null) throw new EmpleadoValidationException("Falta nombre de empleado");
                var original = existing.GetValueOrDefault(payroll.Value);
                var candidate = original is null ? new Empleado { Payroll = payroll.Value, Estado = true }
                    : (Empleado)db.Entry(original).CurrentValues.ToObject();
                candidate.Full_Name = name;
                candidate.User_Name = username ?? candidate.User_Name;
                candidate.Departament = department ?? candidate.Departament;
                candidate.Manager = manager ?? candidate.Manager;
                candidate.Area = Text(Get("Area", "Área")) ?? candidate.Area;
                candidate.Position = Text(Get("Puesto", "Position")) ?? candidate.Position;
                candidate.OUnit = Text(Get("Org Unit", "OUnit")) ?? candidate.OUnit;
                candidate.Correo = Text(Get("E-Mail", "Correo")) ?? candidate.Correo;
                candidate.Estado = State(Get("Estado"), candidate.Estado);
                if (Get("CC") is { } cc) candidate.CC = Integer(cc, "CC");
                EmpleadosService.ValidateLengths(candidate);
                Catalogos_Departamento? dept = null;
                if (department is not null)
                {
                    var key = Normalize(department);
                    if (!departments.TryGetValue(key, out dept))
                    {
                        dept = new Catalogos_Departamento { Nombre_Departamento = string.Join(" ", department.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), Manager_Asignado = "" };
                        departments.Add(key, dept);
                    }
                   
                    candidate.Departamento_Id = dept.Id == 0 ? null : dept.Id;
                    if (dept.Id == 0) newDepartments.Add(dept.Nombre_Departamento);
                }
                var previousDepartment = original is null ? null : DepartmentFor(Values(original), departmentsById, departments);
                if (previousDepartment is not null) affectedDepartments.Add(previousDepartment);
                var effectiveDepartment = dept ?? DepartmentFor(Values(candidate), departmentsById, departments);
                if (effectiveDepartment is not null)
                {
                    affectedDepartments.Add(effectiveDepartment);
                    referenceDepartments.Add(effectiveDepartment);
                }
                var changed = original is null || (dept is not null && dept.Id == 0) || db.Entry(original).Properties.Any(p =>
                    !Equals(p.CurrentValue, p.Metadata.PropertyInfo!.GetValue(candidate)));
                var action = original is null ? "Nuevo" : changed ? "Actualizar" : "Sin cambios";
                rows.Add(new(row, payroll, name, candidate.User_Name, candidate.Departament, candidate.Manager, action, null));
                if (changed) changes.Add((candidate, original, dept));
                projected[payroll.Value] = candidate;
            }
            catch (EmpleadoValidationException e) { rows.Add(new(row, payroll, name, username, department, manager, "Error", e.Message)); }
        }
        if (rows.Count == 0) throw new EmpleadoValidationException("El archivo no contiene empleados");
        var departmentRows = new List<DepartmentPreview>();
        var referenceChanges = new Dictionary<Catalogos_Departamento, string>();
        var projectedManagers = ManagersByDepartment(projected.Values.Select(Values), departmentsById, departments);
        foreach (var department in affectedDepartments.OrderBy(d => d.Nombre_Departamento, StringComparer.OrdinalIgnoreCase))
        {
            var current = originalManagers.GetValueOrDefault(department) ?? [];
            var proposed = projectedManagers.GetValueOrDefault(department) ?? [];
            var currentReference = department.Manager_Asignado ?? "";
            var editable = referenceDepartments.Contains(department) && proposed.Length > 0;
            string? proposedReference = currentReference;
            if (editable)
            {
               
                proposedReference = proposed.FirstOrDefault(m => Normalize(m) == Normalize(currentReference))
                    ?? (proposed.Length == 1 ? proposed[0] : null);
                if (choices.Remove(Normalize(department.Nombre_Departamento), out var choice))
                    proposedReference = proposed.FirstOrDefault(m => Normalize(m) == Normalize(choice))
                        ?? throw new EmpleadoReferenceValidationException($"La referencia elegida para {department.Nombre_Departamento} no corresponde a sus empleados. Vuelve a revisar el archivo.");
            }
            var requiresSelection = editable && proposedReference is null;
            if (proposedReference is not null && Normalize(proposedReference) != Normalize(currentReference))
            {
                if (proposedReference.Length > 50)
                    throw new EmpleadoReferenceValidationException($"La referencia de {department.Nombre_Departamento} excede 50 caracteres.");
                referenceChanges.Add(department, proposedReference);
            }
            var action = department.Id == 0 ? "Nuevo"
                : !current.SequenceEqual(proposed, StringComparer.Ordinal) || referenceChanges.ContainsKey(department) || requiresSelection
                    ? "Actualizar" : "Sin cambios";
            if (action != "Sin cambios")
                departmentRows.Add(new(department.Nombre_Departamento, string.Join(" · ", current), string.Join(" · ", proposed),
                    proposed, requiresSelection, action, currentReference, proposedReference, editable));
        }
        if (choices.Count > 0)
            throw new EmpleadoReferenceValidationException("Se recibieron referencias de departamentos sin managers en esta carga. Vuelve a revisar el archivo.");
        return new(new(rows, newDepartments.Order().ToArray(), rows.Count(r => r.accion == "Nuevo"), rows.Count(r => r.accion == "Actualizar"),
            rows.Count(r => r.accion == "Sin cambios"), rows.Count(r => r.error != null), departmentRows), changes, affectedDepartments.ToList(), referenceChanges);
    }

    public async Task<Preview> PreviewAsync(Stream stream) => (await ReadAsync(stream)).Preview;

    public async Task<int> ImportAsync(Stream stream, string filename, string? actor, IReadOnlyDictionary<string, string>? managerChoices = null)
        => (await ImportWithResultAsync(stream, filename, actor, managerChoices)).procesados;

    public async Task<ImportResult> ImportWithResultAsync(Stream stream, string filename, string? actor,
        IReadOnlyDictionary<string, string>? managerChoices = null)
    {
        var plan = await ReadAsync(stream, managerChoices);
        if (plan.Preview.errores > 0)
            throw new EmpleadoValidationException(string.Join("; ", plan.Preview.filas.Where(r => r.error != null).Select(r => $"Fila {r.fila}: {r.error}")));
        if (plan.Preview.departamentos.Any(d => d.requiereSeleccion))
            throw new EmpleadoReferenceValidationException("Elige la referencia de los departamentos con varios managers antes de confirmar.");
        var newDepartments = plan.Departments.Count(d => d.Id == 0);
        var employeesWithManager = plan.Preview.filas.Count(r => !string.IsNullOrWhiteSpace(r.manager));
        if (plan.Changes.Count == 0 && plan.ReferenceChanges.Count == 0)
            return new(plan.Preview.filas.Count, 0, 0, 0, employeesWithManager, 0, []);

        await using var transaction = await db.Database.BeginTransactionAsync();
        foreach (var (candidate, original, department) in plan.Changes)
        {
            var target = original ?? candidate;

            if (original is not null) db.Entry(original).CurrentValues.SetValues(candidate);
            else db.Empleados.Add(target);
            if (department is not null)
            {
                if (department.Id == 0 && db.Entry(department).State == EntityState.Detached) db.Catalogos_Departamentos.Add(department);
                target.Departamento = department;
            }
        }
        foreach (var (department, reference) in plan.ReferenceChanges)
        {
            department.Manager_Asignado = reference;
            if (db.Entry(department).State != EntityState.Added)
                db.Entry(department).Property(d => d.Manager_Asignado).IsModified = true;
        }
        var detail = $"Carga masiva desde Excel ({filename}): {plan.Preview.nuevos} empleados agregados, {plan.Preview.actualizados} modificados; "
            + $"{newDepartments} departamentos nuevos; {plan.ReferenceChanges.Count} referencias de departamento guardadas; "
            + $"{employeesWithManager} empleados del archivo con manager";
        employees.Movement("Empleados-CargaMasiva", "CARGA_MASIVA", detail[..Math.Min(detail.Length, 1000)], null, null, actor);
        await db.SaveChangesAsync();

     
        var departmentIds = plan.Departments.Select(d => d.Id).ToArray();
        var payrolls = plan.Preview.filas.Select(r => r.payroll!.Value).ToArray();
        var savedEmployees = await db.Empleados.AsNoTracking()
            .Where(e => payrolls.Contains(e.Payroll) || (e.Departamento_Id != null && departmentIds.Contains(e.Departamento_Id.Value)) || e.Departamento_Id == null)
            .Select(e => new EmployeeValues(e.Payroll, e.Departamento_Id, e.Departament, e.Manager)).ToArrayAsync();
        var savedByPayroll = savedEmployees.ToDictionary(e => e.Payroll);
        foreach (var row in plan.Preview.filas)
        {
            if (!savedByPayroll.TryGetValue(row.payroll!.Value, out var persisted)
                || !string.Equals(persisted.Manager, row.manager, StringComparison.Ordinal)
                || !string.Equals(persisted.Department, row.departamento, StringComparison.Ordinal))
                throw new EmpleadoImportPersistenceException($"No se pudo conservar el manager y departamento de la nómina {row.payroll}. La importación se canceló.");
        }
        foreach (var (candidate, _, department) in plan.Changes)
            if (savedByPayroll[candidate.Payroll].DepartmentId != (department?.Id ?? candidate.Departamento_Id))
                throw new EmpleadoImportPersistenceException($"No se pudo vincular el departamento de la nómina {candidate.Payroll}. La importación se canceló.");
        var savedDepartmentEntities = await db.Catalogos_Departamentos.AsNoTracking().ToListAsync();
        var savedById = savedDepartmentEntities.ToDictionary(d => d.Id);
        foreach (var (department, reference) in plan.ReferenceChanges)
            if (!savedById.TryGetValue(department.Id, out var persisted)
                || !string.Equals(persisted.Manager_Asignado, reference, StringComparison.Ordinal))
                throw new EmpleadoImportPersistenceException($"No se pudo guardar la referencia de {department.Nombre_Departamento}. La importación se canceló.");
        var savedByName = savedDepartmentEntities.GroupBy(d => Normalize(d.Nombre_Departamento)).ToDictionary(g => g.Key, g => g.First());
        var savedManagers = ManagersByDepartment(savedEmployees, savedById, savedByName);
        var savedDepartments = savedDepartmentEntities.Where(d => departmentIds.Contains(d.Id))
            .OrderBy(d => d.Nombre_Departamento).Select(d => new DepartmentSaved(d.Id, d.Nombre_Departamento,
                savedManagers.GetValueOrDefault(d) ?? [], d.Manager_Asignado)).ToArray();
        await transaction.CommitAsync();
        return new(plan.Preview.filas.Count, plan.Preview.nuevos, plan.Preview.actualizados,
            newDepartments, employeesWithManager, plan.ReferenceChanges.Count, savedDepartments);
    }
}

public sealed class EmpleadoImportPersistenceException(string message) : Exception(message);
public sealed class EmpleadoReferenceValidationException(string message) : Exception(message);
