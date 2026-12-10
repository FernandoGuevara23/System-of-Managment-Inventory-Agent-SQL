 using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public enum Catalogo { Departamentos, Tipos, Proyectos }
public sealed record CatalogoResult(int Status, object? Data = null, string? Error = null);

public sealed class CatalogosService(InventarioDbContext db, ILogger<CatalogosService> logger,
    ModelosTiposVisibilidadStore modelosTiposVisibilidad)
{
    private const string EquipmentCategory = "EQUIPMENT";
    private const string CellphoneCategory = "CELLPHONE";

    private static string Field(Catalogo c) => c switch {
        Catalogo.Departamentos => "Nombre_Departamento", Catalogo.Tipos => "Nombre_Tipo_Equipo", _ => "Nombre_Proyecto" };
    private static string Missing(Catalogo c) => c switch {
        Catalogo.Departamentos => "Departamento no encontrado", Catalogo.Tipos => "Tipo de equipo no encontrado", _ => "Proyecto no encontrado" };
    private static string Duplicate(Catalogo c) => c switch {
        Catalogo.Departamentos => "El nombre del departamento ya existe", Catalogo.Tipos => "El nombre del tipo de equipo ya existe", _ => "El proyecto ya existe" };
    private static string InvalidName(Catalogo c) => c switch {
        Catalogo.Departamentos => "El nombre del departamento es obligatorio y no puede exceder 100 caracteres",
        Catalogo.Tipos => "El nombre del tipo de equipo es obligatorio y no puede exceder 100 caracteres",
        _ => "El nombre del proyecto es obligatorio y no puede exceder 100 caracteres" };
    private static string? Text(JsonElement body, string field) => body.ValueKind == JsonValueKind.Object
        && body.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static bool Has(JsonElement body, string field) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(field, out _);
    private static string Name(object entity) => entity switch {
        Catalogos_Departamento d => d.Nombre_Departamento, Catalogos_Tipos_Equipo t => t.Nombre_Tipo_Equipo, Proyecto p => p.Nombre_Proyecto,
        _ => throw new ArgumentException("Catálogo desconocido") };
    private static Dictionary<string, object?> DepartmentDto(Catalogos_Departamento d) => new() {
        ["Id"] = d.Id, ["Nombre_Departamento"] = d.Nombre_Departamento, ["Manager_Asignado"] = d.Manager_Asignado };
    private static object Dto(object entity) => entity switch {
        Catalogos_Departamento d => DepartmentDto(d),
        Catalogos_Tipos_Equipo t => new Dictionary<string, object?> { ["Id"] = t.Id, ["Nombre_Tipo_Equipo"] = t.Nombre_Tipo_Equipo, ["Categoria"] = t.Categoria },
        Proyecto p => new Dictionary<string, object?> { ["Id"] = p.Id, ["Nombre_Proyecto"] = p.Nombre_Proyecto },
        _ => throw new ArgumentException("Catálogo desconocido") };

    public async Task<object[]> ListAsync(Catalogo c)
    {
        if (c == Catalogo.Departamentos) return await ListDepartmentsAsync();
        if (c == Catalogo.Tipos)
        {
            var types = await db.Catalogos_Tipos_Equipos.AsNoTracking().ToListAsync();
            var eligibleIds = types.Where(t => !string.Equals(t.Categoria?.Trim(), CellphoneCategory, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.Id).ToArray();
            var activeIds = await modelosTiposVisibilidad.GetActiveTypeIdsAsync(eligibleIds);
            return types.Select(type => (object)TypeDto(type,
                !string.Equals(type.Categoria?.Trim(), CellphoneCategory, StringComparison.OrdinalIgnoreCase)
                && activeIds.Contains(type.Id))).ToArray();
        }
        IEnumerable<object> rows = c switch {
            _ => await db.Proyectos.AsNoTracking().OrderBy(p => p.Nombre_Proyecto).ToListAsync() };
        return rows.Select(Dto).ToArray();
    }

    private static Dictionary<string, object?> TypeDto(Catalogos_Tipos_Equipo type, bool visibleInModels) => new()
    {
        ["Id"] = type.Id,
        ["Nombre_Tipo_Equipo"] = type.Nombre_Tipo_Equipo,
        ["Categoria"] = type.Categoria,
        ["Mostrar_En_Modelos"] = visibleInModels
    };

    public async Task<CatalogoResult> SetModelsVisibilityAsync(int id, bool visible, CancellationToken cancellationToken)
    {
        var type = await db.Catalogos_Tipos_Equipos.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (type is null) return new(404, Error: Missing(Catalogo.Tipos));
        if (string.Equals(type.Categoria?.Trim(), CellphoneCategory, StringComparison.OrdinalIgnoreCase))
            return new(400, Error: "Los tipos de teléfono no se muestran en Modelos.");

        var eligibleIds = await db.Catalogos_Tipos_Equipos.AsNoTracking()
            .Where(t => t.Categoria.Trim().ToUpper() != CellphoneCategory)
            .Select(t => t.Id).ToArrayAsync(cancellationToken);
        var activeIds = await modelosTiposVisibilidad.SetTypeActiveAsync(id, visible, eligibleIds, cancellationToken);
        return new(200, TypeDto(type, activeIds.Contains(id)));
    }

    private static string CompactName(string? value) => string.Join(" ",
        (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private async Task<List<Empleado>> DepartmentEmployeesAsync(int id, string previousName)
    {
  
        var previousKey = CompactName(previousName);
        var names = await db.Catalogos_Departamentos.AsNoTracking()
            .Select(d => d.Nombre_Departamento).ToListAsync();
        var matchLegacy = previousKey.Length > 0 && names.Count(name =>
            string.Equals(CompactName(name), previousKey, StringComparison.OrdinalIgnoreCase)) == 1;
        var candidates = await db.Empleados.AsTracking().Where(e => e.Departamento_Id == id ||
            (matchLegacy && e.Departamento_Id == null && e.Departament != null)).ToListAsync();
        return candidates.Where(e => e.Departamento_Id == id ||
            string.Equals(CompactName(e.Departament), previousKey, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private async Task<object[]> ListDepartmentsAsync(int? id = null)
    {
        var departments = await db.Catalogos_Departamentos.AsNoTracking().ToListAsync();
        var selected = departments.Where(d => id is null || d.Id == id).ToArray();
        if (selected.Length == 0) return [];
        var managers = selected.ToDictionary(d => d.Id, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
       
        var names = departments.GroupBy(d => CompactName(d.Nombre_Departamento), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var assignments = await db.Empleados.AsNoTracking()
            .Where(e => e.Manager != null && e.Manager.Trim() != "")
            .Select(e => new { e.Departamento_Id, e.Departament, e.Manager }).Distinct().ToListAsync();
        foreach (var assignment in assignments)
        {
            var departmentId = assignment.Departamento_Id;
            if (departmentId is null && names.TryGetValue(CompactName(assignment.Departament), out var match))
                departmentId = match;
            if (departmentId is int key && managers.TryGetValue(key, out var assignedManagers))
            {
                var manager = CompactName(assignment.Manager);
                if (manager.Length > 0) assignedManagers.Add(manager);
            }
        }
        return selected.Select(d => {
            var dto = DepartmentDto(d);
            dto["Managers_Empleados"] = managers[d.Id].OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToArray();
            return (object)dto;
        }).ToArray();
    }

    private async Task<object?> FindAsync(Catalogo c, int id) => c switch {
        Catalogo.Departamentos => await db.Catalogos_Departamentos.FindAsync(id),
        Catalogo.Tipos => await db.Catalogos_Tipos_Equipos.FindAsync(id),
        _ => await db.Proyectos.FindAsync(id) };

    public async Task<CatalogoResult> GetAsync(Catalogo c, int id)
    {
        if (c == Catalogo.Departamentos)
        {
            var department = (await ListDepartmentsAsync(id)).FirstOrDefault();
            return department is null ? new(404, Error: Missing(c)) : new(200, department);
        }
        var entity = await FindAsync(c, id);
        return entity is null ? new(404, Error: Missing(c)) : new(200, Dto(entity));
    }

    private Task<bool> ExistsAsync(Catalogo c, string name, int? exceptId = null) => c switch {
        Catalogo.Departamentos => db.Catalogos_Departamentos.AnyAsync(x => x.Nombre_Departamento == name && (!exceptId.HasValue || x.Id != exceptId)),
        Catalogo.Tipos => db.Catalogos_Tipos_Equipos.AnyAsync(x => x.Nombre_Tipo_Equipo == name && (!exceptId.HasValue || x.Id != exceptId)),
        _ => db.Proyectos.AnyAsync(x => x.Nombre_Proyecto == name && (!exceptId.HasValue || x.Id != exceptId)) };

    public async Task<CatalogoResult> CreateAsync(Catalogo c, JsonElement body)
    {
        var name = Text(body, Field(c));
        var manager = Text(body, "Manager_Asignado") ?? "";
        if (c == Catalogo.Departamentos && string.IsNullOrWhiteSpace(name))
            return new(400, Error: "Se requiere Nombre_Departamento");
        if (c == Catalogo.Tipos && string.IsNullOrEmpty(name)) return new(400, Error: "Se requiere Nombre_Tipo_Equipo");
        if (c == Catalogo.Proyectos) name = (name ?? "").Trim();
        if (name!.Length > 100) return new(400, Error: InvalidName(c));
        var category = c == Catalogo.Tipos ? (Text(body, "Categoria") ?? EquipmentCategory).Trim().ToUpperInvariant() : EquipmentCategory;
        if (c == Catalogo.Tipos && category is not (EquipmentCategory or CellphoneCategory))
            return new(400, Error: "La categoría del tipo debe ser EQUIPMENT o CELLPHONE");
        if (c == Catalogo.Departamentos && manager!.Length > 50)
            return new(400, Error: "El manager asignado no puede exceder 50 caracteres");
        if (await ExistsAsync(c, name)) return new(400, Error: Duplicate(c));
        object entity = c switch {
            Catalogo.Departamentos => new Catalogos_Departamento { Nombre_Departamento = name, Manager_Asignado = manager! },
            Catalogo.Tipos => new Catalogos_Tipos_Equipo { Nombre_Tipo_Equipo = name, Categoria = category },
            _ => new Proyecto { Nombre_Proyecto = name } };
        db.Add(entity);
        return await SaveAsync(entity, 201, 400);
    }

    public async Task<CatalogoResult> UpdateAsync(Catalogo c, int id, JsonElement body)
    {
        if (c != Catalogo.Proyectos && (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any()))
            return new(400, Error: "No se proporcionaron datos para actualizar");
      
        await using var transaction = c == Catalogo.Departamentos
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
        var entity = await FindAsync(c, id);
        if (entity is null) return new(400, Error: Missing(c));
        var oldName = Name(entity);
        var name = (Has(body, Field(c)) || c == Catalogo.Proyectos ? Text(body, Field(c)) ?? "" : oldName).Trim();
        if (name.Length is 0 or > 100) return new(400, Error: InvalidName(c));
        if (await ExistsAsync(c, name, id)) return new(400, Error: Duplicate(c));
        var employeesUpdated = 0;
        List<Empleado>? departmentEmployees = null;
        if (entity is Catalogos_Departamento department)
        {
            var manager = (Has(body, "Manager_Asignado") ? Text(body, "Manager_Asignado") ?? "" : department.Manager_Asignado).Trim();
            if (manager.Length > 50) return new(400, Error: "El manager asignado no puede exceder 50 caracteres");
            var previousManager = CompactName(department.Manager_Asignado);
            var renamed = !string.Equals(oldName, name, StringComparison.Ordinal);
            var replaceManager = Has(body, "Manager_Asignado") && previousManager.Length > 0
                && !string.Equals(department.Manager_Asignado, manager, StringComparison.Ordinal);
            if (renamed || replaceManager)
            {
                departmentEmployees = await DepartmentEmployeesAsync(id, oldName);
                foreach (var employee in departmentEmployees)
                {
                    if (renamed)
                    {
                        employee.Departament = name;
                        employee.Departamento_Id = id;
                    }
        
                    if (replaceManager && string.Equals(CompactName(employee.Manager), previousManager, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(employee.Manager, manager, StringComparison.Ordinal))
                    {
                        employee.Manager = manager.Length == 0 ? null : manager;
                        employeesUpdated++;
                    }
                }
            }
            department.Nombre_Departamento = name;
            department.Manager_Asignado = manager;
        }
        else if (entity is Catalogos_Tipos_Equipo type)
        {
            var normalized = oldName.Trim().ToLowerInvariant();
            var equipment = await db.Equipos.Where(x => x.Tipo_Equipo_Id == id ||
                (x.Tipo_Equipo_Id == null && x.Tipo_Equipo.Trim().ToLower() == normalized)).ToListAsync();
            var category = (Has(body, "Categoria") ? Text(body, "Categoria") ?? "" : type.Categoria).Trim().ToUpperInvariant();
            if (category is not (EquipmentCategory or CellphoneCategory))
                return new(400, Error: "La categoría del tipo debe ser EQUIPMENT o CELLPHONE");
            type.Nombre_Tipo_Equipo = name;
            type.Categoria = category;
            foreach (var item in equipment) { item.Tipo_Equipo = name; item.Tipo_Equipo_Id = id; }
        }
        else ((Proyecto)entity).Nombre_Proyecto = name;
      
        var result = await SaveAsync(entity, 200, 400);
        if (result.Error is not null) return result;
        if (transaction is not null) await transaction.CommitAsync();
        if (c == Catalogo.Departamentos && result.Data is Dictionary<string, object?> dto)
        {
            dto["Empleados_Manager_Actualizados"] = employeesUpdated;
            if (departmentEmployees is not null)
                dto["Managers_Empleados"] = departmentEmployees.Select(e => CompactName(e.Manager))
                    .Where(manager => manager.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(manager => manager, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return result;
    }

    public Task<CatalogoResult> RenameManagerAsync(JsonElement body) => ChangeManagerAsync(body, false);
    public Task<CatalogoResult> RemoveManagerAsync(JsonElement body) => ChangeManagerAsync(body, true);

    private async Task<CatalogoResult> ChangeManagerAsync(JsonElement body, bool remove)
    {
        var previous = CompactName(Text(body, "Manager_Anterior"));
        var manager = remove ? "" : CompactName(Text(body, "Manager_Nuevo"));
        if (previous.Length is 0 or > 50)
            return new(400, Error: "Indica el manager actual, de hasta 50 caracteres.");
        if (!remove && (manager.Length is 0 or > 50))
            return new(400, Error: "Indica el manager anterior y el nuevo nombre, de hasta 50 caracteres.");
        if (remove && (!body.TryGetProperty("Confirmar", out var confirmation) || confirmation.ValueKind != JsonValueKind.True))
            return new(400, Error: "Confirma que deseas quitar al manager de los departamentos y empleados seleccionados.");
        if (!remove && string.Equals(previous, manager, StringComparison.Ordinal))
            return new(400, Error: "Escribe un nombre de manager diferente al actual.");
        if (!body.TryGetProperty("Departamento_Ids", out var selection) || selection.ValueKind != JsonValueKind.Array
            || selection.GetArrayLength() is 0 or > 1000)
            return new(400, Error: "Selecciona entre 1 y 1000 departamentos.");
        var ids = new HashSet<int>();
        foreach (var item in selection.EnumerateArray())
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var id) || id <= 0 || !ids.Add(id))
                return new(400, Error: "La selección contiene departamentos inválidos o repetidos.");

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var selectedIds = ids.ToArray();
        var departments = await db.Catalogos_Departamentos.AsTracking().Where(d => selectedIds.Contains(d.Id)).OrderBy(d => d.Id).ToListAsync();
        if (departments.Count != ids.Count)
            return new(409, Error: "Algún departamento ya no existe. Actualiza el catálogo y vuelve a seleccionar.");


        var allNames = await db.Catalogos_Departamentos.AsNoTracking().Select(d => new { d.Id, d.Nombre_Departamento }).ToListAsync();
        var legacyIds = allNames.GroupBy(d => CompactName(d.Nombre_Departamento), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Count() == 1 && ids.Contains(g.First().Id))
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var candidates = await db.Empleados.AsTracking().Where(e =>
            (e.Departamento_Id.HasValue && selectedIds.Contains(e.Departamento_Id.Value)) ||
            (e.Departamento_Id == null && e.Departament != null)).ToListAsync();
        var employees = departments.ToDictionary(d => d.Id, _ => new List<Empleado>());
        foreach (var employee in candidates)
        {
            var departmentId = employee.Departamento_Id;
            if (departmentId is null && legacyIds.TryGetValue(CompactName(employee.Departament), out var legacyId)) departmentId = legacyId;
            if (departmentId is int key && employees.TryGetValue(key, out var group)
                && string.Equals(CompactName(employee.Manager), previous, StringComparison.OrdinalIgnoreCase)) group.Add(employee);
        }
        bool MatchesReference(Catalogos_Departamento department) =>
            string.Equals(CompactName(department.Manager_Asignado), previous, StringComparison.OrdinalIgnoreCase);

        if (departments.Any(d => !MatchesReference(d) && employees[d.Id].Count == 0))
            return new(409, Error: "El manager ya no está asociado a algún departamento seleccionado. Actualiza el catálogo antes de guardar.");

        var referencesUpdated = 0; var employeesUpdated = 0;
        foreach (var department in departments)
        {
            if (MatchesReference(department)) { department.Manager_Asignado = manager; referencesUpdated++; }
            foreach (var employee in employees[department.Id])
            {
                var newEmployeeManager = remove ? null : manager;
                if (string.Equals(employee.Manager, newEmployeeManager, StringComparison.Ordinal)) continue;
                employee.Manager = newEmployeeManager;
                employeesUpdated++;
            }
        }
        var result = await SaveAsync(null, 200, 400);
        if (result.Error is not null) return result;
        await transaction.CommitAsync();
        return new(200, new Dictionary<string, object?> {
            ["Manager_Anterior"] = previous, ["Manager_Nuevo"] = manager, ["Manager_Eliminado"] = remove,
            ["Departamentos_Seleccionados"] = departments.Count,
            ["Departamentos_Actualizados"] = referencesUpdated,
            ["Empleados_Manager_Actualizados"] = employeesUpdated
        });
    }

    public async Task<CatalogoResult> DeleteAsync(Catalogo c, int id)
    {
        await using var transaction = c == Catalogo.Departamentos
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
        var entity = await FindAsync(c, id);
        var failureStatus = c == Catalogo.Departamentos ? 400 : 404;
        if (entity is null) return new(failureStatus, Error: Missing(c));
        if (c == Catalogo.Proyectos)
        {
            if (await db.Equipos.AnyAsync(x => x.Id_Proyecto == id))
                return new(409, Error: "No se puede eliminar un proyecto con equipos asignados");
            failureStatus = 409;
        }
        else if (c == Catalogo.Departamentos)
        {
            foreach (var employee in await DepartmentEmployeesAsync(id, Name(entity)))
            {
                employee.Departamento_Id = null;
                employee.Departament = null;
                employee.Manager = null;
            }
        }
        else
        {
            foreach (var item in await db.Equipos.Where(x => x.Tipo_Equipo_Id == id).ToListAsync())
                item.Tipo_Equipo_Id = null;
        }
        db.Remove(entity);
        var result = await SaveAsync(null, 200, failureStatus);
        if (result.Error is null && transaction is not null) await transaction.CommitAsync();
        return result;
    }

    private async Task<CatalogoResult> SaveAsync(object? entity, int success, int failure)
    {
        try
        {
            await db.SaveChangesAsync();
            return new(success, entity is null ? null : Dto(entity));
        }
        catch (DbUpdateException error)
        {
            logger.LogWarning(error, "No se pudo guardar el catálogo; se revierte la operación.");
            db.ChangeTracker.Clear();
            return new(failure, Error: "No se pudo guardar el catálogo. Comprueba nombres duplicados, referencias y límites de los campos.");
        }
    }
}
