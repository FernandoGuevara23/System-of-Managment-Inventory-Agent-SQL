using System.Text.Json;
using System.Text.RegularExpressions;

namespace TRG2._0_VNET.Services.Agente;

public static class SqlParameterNormalizer
{
    private static readonly Regex ParameterPattern = new(
        @"\A@?[A-Za-z_][A-Za-z0-9_]{0,63}\z",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100)
    );

    public static bool TryNormalize(
        string rawResponse,
        out Dictionary<string, JsonElement> normalized)
    {
        normalized = new Dictionary<string, JsonElement>(
            StringComparer.OrdinalIgnoreCase
        );

        using var document = JsonDocument.Parse(rawResponse);

        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            return false;

        // Detectar propiedades duplicadas en la respuesta.
        var properties = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase
        );

        JsonElement parameters = default;

        foreach (var property in root.EnumerateObject())
        {
            if (!properties.Add(property.Name))
                return false;

            if (property.Name.Equals(
                "parameters",
                StringComparison.OrdinalIgnoreCase))
            {
                parameters = property.Value;
            }
        }

        if (parameters.ValueKind != JsonValueKind.Object)
            return false;

        var result = new Dictionary<string, JsonElement>(
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var parameter in parameters.EnumerateObject())
        {
            string name = parameter.Name;

            // 1. Comprobar el formato del nombre.
            if (!ParameterPattern.IsMatch(name))
                return false;

            // 2. Agregar @ cuando sea necesario.
            if (!name.StartsWith("@"))
            {
                name = "@" + name;
            }

            // 3. Detectar duplicados después de normalizar.
            if (!result.TryAdd(
                name,
                parameter.Value.Clone()))
            {
                return false;
            }
        }

        normalized = result;

        return true;
    }
}