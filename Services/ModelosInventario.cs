using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace TRG2._0_VNET.Services;

public sealed partial class ModelosEquiposService
{
    public sealed record SerieHostname(string prefijo, string ultimo, string? siguiente, int cantidad,
        bool inicia_consecutivo, string? hostname_base);
    public sealed record ModeloInventario(string clave, string modelo, string marca, int cantidad,
        int disponibles, int asignados, int sin_hostname, int sin_consecutivo, SerieHostname[] series);
    public sealed record TipoInventario(string clave, string tipo, int cantidad, ModeloInventario[] modelos);
    public sealed record TotalesInventario(int equipos, int modelos, int tipos, int disponibles, int asignados);
    public sealed record ResumenInventario(TotalesInventario totales, TipoInventario[] tipos);
    public sealed record EquipoInventario(string service_tag, string? hostname, string tipo, string marca,
        string modelo, string estado, string? mac, string? ubicacion, string? mq_asset, int? payroll,
        string? empleado, string? proyecto, DateTime fecha_creacion);

    private sealed record InventarioRow(string Tag, string Type, int? CatalogTypeId, string? CatalogType, string? Category,
        string Brand, string Model, string? Hostname, string State, bool Visible, bool Assigned,
        int? Payroll, string? Employee, string? Location, string? Mac, string? Asset, string? Project, DateTime Created);
    private sealed record HostSequence(string Prefix, BigInteger Number, int Width, string Hostname, bool HasSuffix = true);
    private sealed record InventarioData(InventarioRow[] Rows, string[] AllHostnames);

    private static string CleanLabel(string? value) => Regex.Replace((value ?? "").Trim(), @"\s+", " ");
    private static string InventoryKey(string? value) => ModelosCaseFold.Fold(CleanLabel(value));
    private static string GroupKey(string type, string brand, string model) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[] {
            InventoryKey(type), InventoryKey(brand), InventoryKey(model) }))));

    private async Task<InventarioData> InventoryRows(CancellationToken token)
    {
        var catalog = await db.Catalogos_Tipos_Equipos.AsNoTracking()
            .Select(t => new { t.Id, t.Nombre_Tipo_Equipo, t.Categoria }).ToListAsync(token);
        var eligibleTypeIds = catalog.Where(t => !EquiposService.IsCellphoneCategory(t.Categoria)).Select(t => t.Id).ToArray();
        var activeTypeIds = await modelosTiposVisibilidad.GetActiveTypeIdsAsync(eligibleTypeIds, token);
        var byName = catalog.ToLookup(t => InventoryKey(t.Nombre_Tipo_Equipo));

        var rows = await db.Equipos.AsNoTracking().Select(e => new InventarioRow(
            e.Service_Tag, e.Tipo_Equipo,
            e.Tipo_EquipoNavigation == null ? null : e.Tipo_EquipoNavigation.Id,
            e.Tipo_EquipoNavigation == null ? null : e.Tipo_EquipoNavigation.Nombre_Tipo_Equipo,
            e.Tipo_EquipoNavigation == null ? null : e.Tipo_EquipoNavigation.Categoria,
            e.Marca, e.Modelo, e.Hostname, e.Estado,
            e.Estado.Trim().ToLower() != "inactivo" && !db.Equipos_liberados.Any(l => l.Service_Tag == e.Service_Tag),
            e.Payroll != null && e.PayrollNavigation != null, e.Payroll,
            e.PayrollNavigation == null ? null : e.PayrollNavigation.Full_Name,
            e.Location, e.MAC, e.MQ_Asset,
            e.Id_ProyectoNavigation == null ? null : e.Id_ProyectoNavigation.Nombre_Proyecto, e.Fecha_Creacion))
            .ToListAsync(token);
        var visible = new List<InventarioRow>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var matchingTypes = byName[InventoryKey(row.Type)].ToArray();
            var catalogTypeId = row.CatalogTypeId ?? (matchingTypes.Length == 1 ? matchingTypes[0].Id : null);
            if (!row.Visible || EquiposService.IsCellphoneCategory(row.Category)
                || matchingTypes.Any(t => EquiposService.IsCellphoneCategory(t.Categoria))
                || catalogTypeId is not int typeId || !activeTypeIds.Contains(typeId)
                || CartasService.Phone(row.Type ?? "") || CartasService.Phone(row.CatalogType ?? "")) continue;
            var type = CleanLabel(row.CatalogType ?? matchingTypes.FirstOrDefault()?.Nombre_Tipo_Equipo ?? row.Type);
            visible.Add(row with { Type = type, Brand = CleanLabel(row.Brand), Model = CleanLabel(row.Model) });
        }
        return new InventarioData(visible.ToArray(), rows.Where(r => !string.IsNullOrWhiteSpace(r.Hostname)).Select(r => r.Hostname!).ToArray());
    }

    private static HostSequence? ParseSequence(string? hostname)
    {
        var host = (hostname ?? "").Trim().ToUpperInvariant();
        if (host.Length == 0 || host.Length > 50) return null;
        var start = host.Length;
        while (start > 0 && char.IsAsciiDigit(host[start - 1])) start--;
        if (start == host.Length) return null;
        return new HostSequence(host[..start], BigInteger.Parse(host[start..], CultureInfo.InvariantCulture), host.Length - start, hostname!.Trim());
    }

    private static SerieHostname[] HostSeries(IEnumerable<InventarioRow> rows, Dictionary<string, HashSet<BigInteger>> occupied)
    {

        return rows.Where(r => !string.IsNullOrWhiteSpace(r.Hostname))
            .Select(r => ParseSequence(r.Hostname)
                ?? new HostSequence(r.Hostname!.Trim().ToUpperInvariant(), BigInteger.Zero, 2, r.Hostname.Trim(), false))
            .GroupBy(s => s.Prefix, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var numbered = group.Where(s => s.HasSuffix).ToArray();
                var last = numbered.Length > 0
                    ? numbered.OrderByDescending(s => s.Number).ThenByDescending(s => s.Width).First()
                    : group.First();
                var next = last.Number + 1;
                var used = occupied.GetValueOrDefault(last.Prefix);
                while (used?.Contains(next) == true) next++;
                var suggestion = last.Prefix + next.ToString("D" + last.Width, CultureInfo.InvariantCulture);
                return new SerieHostname(last.Prefix, last.Hostname, suggestion.Length <= 50 ? suggestion : null,
                    group.Count(), numbered.Length == 0, group.FirstOrDefault(s => !s.HasSuffix)?.Hostname);
            }).ToArray();
    }

    public async Task<ResumenInventario> InventorySummary(CancellationToken token)
    {
        var inventory = await InventoryRows(token);
    
        var releasedNames = await db.Equipos_liberados.AsNoTracking().Where(e => e.Hostname != null)
            .Select(e => e.Hostname!).Distinct().ToListAsync(token);
        var previousNames = await db.Movimientos_Equipos.AsNoTracking().Where(e => e.Hostname != null)
            .Select(e => e.Hostname!).Distinct().ToListAsync(token);
        var occupied = inventory.AllHostnames.Concat(releasedNames).Concat(previousNames)
            .Select(ParseSequence).OfType<HostSequence>().GroupBy(s => s.Prefix, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Number).ToHashSet(), StringComparer.OrdinalIgnoreCase);
        var types = inventory.Rows.GroupBy(r => InventoryKey(r.Type)).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(type => new TipoInventario(GroupKey(type.First().Type, "", ""), type.First().Type, type.Count(),
                type.GroupBy(r => (Brand: InventoryKey(r.Brand), Model: InventoryKey(r.Model)))
                    .OrderBy(g => g.Key.Brand, StringComparer.Ordinal).ThenBy(g => g.Key.Model, StringComparer.Ordinal)
                    .Select(model =>
                    {
                        var first = model.First();
                        var assigned = model.Count(r => r.Assigned);
                        return new ModeloInventario(GroupKey(first.Type, first.Brand, first.Model), first.Model, first.Brand,
                            model.Count(), model.Count() - assigned, assigned, model.Count(r => string.IsNullOrWhiteSpace(r.Hostname)),
                            model.Count(r => !string.IsNullOrWhiteSpace(r.Hostname) && ParseSequence(r.Hostname) == null), HostSeries(model, occupied));
                    }).ToArray())).ToArray();
        var assignedTotal = inventory.Rows.Count(r => r.Assigned);
        return new ResumenInventario(new TotalesInventario(inventory.Rows.Length, types.Sum(t => t.modelos.Length),
            types.Length, inventory.Rows.Length - assignedTotal, assignedTotal), types);
    }

    public async Task<EquipoInventario[]> InventoryDetails(string model, string type, string brand, CancellationToken token)
    {
        var inventory = await InventoryRows(token);
        return inventory.Rows.Where(r => InventoryKey(r.Model) == InventoryKey(model)
                && InventoryKey(r.Type) == InventoryKey(type) && InventoryKey(r.Brand) == InventoryKey(brand))
            .OrderBy(r => r.Hostname, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Tag, StringComparer.OrdinalIgnoreCase)
            .Select(r => new EquipoInventario(r.Tag, r.Hostname, r.Type, r.Brand, r.Model, r.State,
                r.Mac, r.Location, r.Asset, r.Payroll, r.Employee, r.Project, r.Created)).ToArray();
    }
}
