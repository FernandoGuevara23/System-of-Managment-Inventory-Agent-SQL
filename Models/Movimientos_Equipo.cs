using System;
using System.Collections.Generic;

namespace TRG2._0_VNET.Models;

public partial class Movimientos_Equipo
{
    public int Id { get; set; }

    public string? Modulo { get; set; }

    public string Service_Tag { get; set; } = null!;

    public string Accion { get; set; } = null!;

    public string Detalle { get; set; } = null!;

    public int? Payroll_Anterior { get; set; }

    public int? Payroll_Nuevo { get; set; }

    public string? Usuario { get; set; }

    public DateTime Fecha { get; set; }

    public string? Hostname { get; set; }
}

public static class ModulosHistorial
{
    public const string Equipos = "EQUIPOS";
    public const string Cartas = "CARTAS";
    public const string Scrap = "SCRAP";
    public const string Donaciones = "DONACIONES";
    public const string Produccion = "PRODUCCION";
    public const string Ventas = "VENTAS";
    public const string Lineas = "LINEAS";
    public const string Empleados = "EMPLEADOS";

    public static string? Etiqueta(string? modulo) => modulo switch
    {
        Equipos => "Equipos",
        Cartas => "Cartas responsivas",
        Scrap => "Scrap",
        Donaciones => "Donaciones",
        Produccion => "Producción",
        Ventas => "Ventas",
        Lineas => "Líneas",
        Empleados => "Empleados",
        _ => modulo
    };
}
