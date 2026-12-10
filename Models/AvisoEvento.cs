namespace TRG2._0_VNET.Models;

public sealed record AvisoEvento(
    Guid Id,
    string Nombre,
    string Descripcion,
    DateOnly Fecha,
    string Autor,
    bool Activo,
    DateTimeOffset CreadoEn,
    DateTimeOffset ActualizadoEn);

public sealed record AvisoEventoRequest(string? Nombre, string? Descripcion);

public sealed record AvisoEventoEstadoRequest(bool Activo);
