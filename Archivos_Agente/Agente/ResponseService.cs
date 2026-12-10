using System.Globalization;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class ResponseService
{
    public string BuildResponse(QueryResultDto result)
    {
        // Caso 1: Sin resultados.
        if (result.Rows.Count == 0)
        {
            return "No se encontraron resultados " +
                   "para los criterios de tu consulta.";
        }

        // Caso 2: Un único valor.
        if (result.Columns.Count == 1 &&
            result.Rows.Count == 1)
        {
            var value = result.Rows[0][0];

            if (value is null)
            {
                return "La consulta no devolvió " +
                       "un valor disponible.";
            }

            string formattedValue = Convert.ToString(
                value,
                CultureInfo.GetCultureInfo("es-MX")
            ) ?? string.Empty;

            return $"El resultado de tu consulta es " +
                   $"{formattedValue}.";
        }

        // Caso 3: Resultados limitados por el ejecutor.
        if (result.Truncated)
        {
            return $"Se muestran los primeros " +
                   $"{result.RowCount} resultados. " +
                   "Existen registros adicionales.";
        }

        // Caso 4: Listados y agrupaciones.
        return $"La consulta devolvió " +
               $"{result.RowCount} filas de resultados. " +
               "Puedes consultar el detalle en la tabla.";
    }
}