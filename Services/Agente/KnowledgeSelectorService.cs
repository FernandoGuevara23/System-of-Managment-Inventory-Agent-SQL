using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TRG2._0_VNET.Services.Agente;

public class KnowledgeSelectorService
{
    private readonly IWebHostEnvironment _environment;

    private const string InventoryDomain = "inventario";
    private const string MovementDomain = "movimientos";
    private const string RelatedDomain = "movimientos_equipos";
    private const string EquipmentDetailDomain = "equipos_detalle";
    private const string EmployeeDomain = "empleados";

    private static readonly JsonSerializerOptions JsonOptions =
        new()
        {
            PropertyNameCaseInsensitive = true
        };

    public KnowledgeSelectorService(IWebHostEnvironment environment)
    {
        _environment = environment;
    }

    public class KnowledgeDomain
    {
        public string Id { get; set; } = string.Empty;
        public string View { get; set; } = string.Empty;
        public string KnowledgeFile { get; set; } = string.Empty;
        public List<string> Keywords { get; set; } = new();

        // Opcional. Atributos actuales que el dominio relacional
        // realmente puede consultar en su vista autorizada.
        public List<string> CurrentAttributeKeywords { get; set; } = new();
    }

    // 1. Cargar el catálogo y verificar su coherencia con el registro.
    public async Task<List<KnowledgeDomain>> GetCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        string path = Path.Combine(
            _environment.ContentRootPath,
            "Knowledge",
            "catalog.json"
        );

        string json = await File.ReadAllTextAsync(path, cancellationToken);

        var catalog = JsonSerializer.Deserialize<List<KnowledgeDomain>>(
            json, JsonOptions);

        if (catalog is null || catalog.Count == 0)
        {
            throw new InvalidOperationException(
                "Catálogo de conocimiento inválido.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in catalog)
        {
            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.Id) ||
                !seen.Add(entry.Id) ||
                !KnowledgeRegistry.IsRegistered(entry.Id) ||
                entry.Keywords is null ||
                entry.CurrentAttributeKeywords is null ||
                entry.Keywords.Any(string.IsNullOrWhiteSpace) ||
                entry.CurrentAttributeKeywords.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidOperationException(
                    "El catálogo contiene un dominio o palabras clave inválidas.");
            }

            var definition = KnowledgeRegistry.GetRegisteredDefinition(entry.Id);

            if (!string.Equals(entry.View,
                    $"{definition.Schema}.{definition.View}",
                    StringComparison.Ordinal) ||
                !string.Equals(entry.KnowledgeFile,
                    definition.KnowledgeFile,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "El catálogo no coincide con el registro de dominios.");
            }

            // Utilizar siempre el ID canónico.
            entry.Id = definition.Id;
        }

        // No permitir una configuración incompleta de esta etapa.
        if (!seen.Contains(InventoryDomain) ||
            !seen.Contains(MovementDomain) ||
            !seen.Contains(RelatedDomain) ||
            !seen.Contains(EquipmentDetailDomain) ||
            !seen.Contains(EmployeeDomain))
        {
            throw new InvalidOperationException(
                "Faltan dominios en el catálogo de conocimiento.");
        }

        return catalog;
    }

    // 2. Selección determinista, sin llamadas al LLM.
    public async Task<List<KnowledgeDomain>> SelectAsync(
        string question,
        string? previousDomain = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question))
            return new List<KnowledgeDomain>();

        var catalog = await GetCatalogAsync(cancellationToken);

        var inventory = catalog.Single(d => SameDomain(d.Id, InventoryDomain));
        var movements = catalog.Single(d => SameDomain(d.Id, MovementDomain));
        var related = catalog.Single(d => SameDomain(d.Id, RelatedDomain));
        var equipmentDetail = catalog.Single(d => SameDomain(d.Id, EquipmentDetailDomain));
        var employees = catalog.Single(d => SameDomain(d.Id, EmployeeDomain));

        string text = Normalize(question);

        if (string.IsNullOrWhiteSpace(text))
            return new List<KnowledgeDomain>();

        bool explicitInventory = HasAnyPhrase(text, inventory.Keywords);
        bool explicitMovement = HasAnyPhrase(text, movements.Keywords);
        bool explicitRelation = HasAnyPhrase(text, related.Keywords);
        bool currentAttribute = HasAnyPhrase(text, related.CurrentAttributeKeywords);

        string[] generalInventoryTerms =
        {
            "equipo", "equipos", "marca", "marcas",
            "modelo", "modelos", "departamento", "departamentos",
            "proyecto", "proyectos", "ubicacion", "inventario",
            "categoria", "tipo de equipo"
        };

        bool generalInventory = HasAnyPhrase(text, generalInventoryTerms);

        // Estos atributos NO pertenecen a MovimientosEquipos.
        // Evitar que se pierda un filtro de negocio al seleccionar
        // un dominio que no puede responderlo.
        string[] unsupportedRelatedAttributes =
        {
            "departamento", "departamentos", "area", "areas",
            "ubicacion", "ubicaciones", "categoria", "categorias",
            "empleado", "empleados", "sin asignar",
            "nomina", "payroll", "hostname", "imei"
        };

        bool unsupportedAttribute = HasAnyPhrase(
            text, unsupportedRelatedAttributes);

        string[] explicitReferences =
        {
            "de ellos", "de ellas", "de esos", "de esas",
            "de estos", "de estas", "los anteriores", "las anteriores",
            "del mismo periodo", "en ese periodo", "en el mismo periodo",
            "de esos equipos", "de esos movimientos",
            "cuantos son", "cuantas son"
        };

        bool reference = HasAnyPhrase(text, explicitReferences);

        bool shortGrouping =
            text.StartsWith("por ", StringComparison.Ordinal) ||
            text.StartsWith("cuantos por ", StringComparison.Ordinal) ||
            text.StartsWith("cuantas por ", StringComparison.Ordinal);

        bool followUp = reference || shortGrouping ||
            text.StartsWith("y ", StringComparison.Ordinal);

        bool reset = HasAnyPhrase(text, new[]
        {
            "todo el historial", "todos los movimientos",
            "todo el inventario", "total general", "sin filtros",
            "sin filtro de fecha", "sin limite temporal"
        });

        // 2.1. Preservar la selección histórica anterior. Sus vistas
        // no contienen nombres, nóminas o atributos de empleados.
        // El dominio nuevo no se usa como sustituto del historial.
        if (!explicitMovement && !explicitRelation)
        {
            var expansion = SelectCurrentEntities(
                text, previousDomain, followUp, reset,
                explicitInventory, generalInventory,
                inventory, equipmentDetail, employees,
                movements, related);

            if (expansion is not null)
                return expansion;
        }
        else if (followUp && !reset &&
            (SameDomain(previousDomain, EmployeeDomain) ||
             SameDomain(previousDomain, EquipmentDetailDomain)))
        {
            // No transferir filtros ni identidades desde vistas actuales
            // a un historial por simple referencia conversacional.
            var previous = SameDomain(previousDomain, EmployeeDomain)
                ? employees : equipmentDetail;

            return new List<KnowledgeDomain> { previous, movements };
        }

        // 3. Dos solicitudes independientes no equivalen a una
        // relación entre dominios. Mantener el comportamiento de
        // aclaración del AgentService (más de un dominio).
        bool listsBoth = Regex.IsMatch(
            text,
            @"\b(?:equipos|inventario(?: actual)?|existencias|stock actual)\s+(?:y|e)\s+(?:movimientos|historial|eventos)\b" +
            @"|\b(?:movimientos|historial|eventos)\s+(?:y|e)\s+(?:equipos|inventario(?: actual)?|existencias|stock actual)\b",
            RegexOptions.CultureInvariant);

        bool multipleQuestions =
            explicitMovement &&
            (generalInventory || explicitInventory) &&
            Regex.IsMatch(text,
                @"\S\s+(?:y|e)\s+(?:cuantos|cuantas|cuanto|cuanta|muestrame|dime|lista)\b",
                RegexOptions.CultureInvariant);

        if (listsBoth || multipleQuestions)
            return new List<KnowledgeDomain> { inventory, movements };

        // 4. No inventar atributos que la vista combinada no contiene.
        if ((explicitMovement || explicitRelation) && unsupportedAttribute)
            return new List<KnowledgeDomain> { inventory, movements };

        // 5. Seguimientos que dependen del conjunto anterior.
        // Los cambios de dominio implícitos se aclaran: la memoria
        // actual no transfiere filtros de forma segura entre vistas.
        if (followUp && !reset && SameDomain(previousDomain, RelatedDomain))
        {
            if (reference || shortGrouping || currentAttribute || explicitRelation)
                return Only(related);

            // Una nueva petición vaga tras un dominio relacional
            // puede pedir un total global o conservar el subconjunto.
            if (explicitMovement)
                return new List<KnowledgeDomain> { movements, related };

            if (explicitInventory || generalInventory)
                return new List<KnowledgeDomain> { inventory, related };

            return Only(related);
        }

        if (reference && !reset &&
            SameDomain(previousDomain, InventoryDomain) &&
            (explicitMovement || explicitRelation))
        {
            return new List<KnowledgeDomain> { inventory, related };
        }

        if (followUp && !reset &&
            SameDomain(previousDomain, MovementDomain) &&
            (currentAttribute || explicitRelation || unsupportedAttribute))
        {
            return new List<KnowledgeDomain> { movements, related };
        }

        // 6. Consulta relacional explícita, por ejemplo
        // movimientos por marca o reasignaciones por proyecto.
        // "Equipos" a secas NO es una señal relacional:
        // Movimientos ya dispone de Service_Tag.
        if (explicitRelation || (explicitMovement && currentAttribute))
            return Only(related);

        // 7. Si se mencionan módulos independientes, aclarar.
        if (explicitMovement && explicitInventory)
            return new List<KnowledgeDomain> { inventory, movements };

        if (explicitMovement)
            return Only(movements);

        if (explicitInventory)
            return Only(inventory);

        // 8. Conservar el dominio en seguimientos convencionales.
        if (followUp && !reset && !string.IsNullOrWhiteSpace(previousDomain))
        {
            var previous = catalog.FirstOrDefault(
                domain => SameDomain(domain.Id, previousDomain));

            if (previous is not null)
                return Only(previous);
        }

        // 9. Consultas generales de inventario.
        if (generalInventory)
            return Only(inventory);

        // 10. No inventar un dominio si no existe evidencia suficiente.
        return new List<KnowledgeDomain>();
    }

    // null: continuar con el selector anterior.
    // lista vacía: abstenerse; no inferir otra vista para datos ausentes.
    // Uno o varios dominios: seleccionar o solicitar aclaración.
    private static List<KnowledgeDomain>? SelectCurrentEntities(
        string text,
        string? previousDomain,
        bool followUp,
        bool reset,
        bool explicitInventory,
        bool generalInventory,
        KnowledgeDomain inventory,
        KnowledgeDomain detail,
        KnowledgeDomain employees,
        KnowledgeDomain movements,
        KnowledgeDomain related)
    {
        bool employeeTerm = HasAnyPhrase(text, employees.Keywords);
        bool detailTerm = HasAnyPhrase(text, detail.Keywords);
        bool equipmentTerm = HasAnyPhrase(text, new[]
        {
            "equipo", "equipos", "activo de inventario"
        });

        bool employeeHead = Regex.IsMatch(text,
            @"\b(?:cuantos|cuantas|que|cuales|cual|busca|buscar|encuentra|muestrame|lista|listar|total de|cantidad de)\s+(?:(?:los|las|el|la|al|un|una|de)\s+)*(?:empleados?|colaboradores?|personal)\b",
            RegexOptions.CultureInvariant);

        bool employeeOfEquipment = HasAnyPhrase(text, new[]
        {
            "quien tiene", "empleado asignado al equipo",
            "tiene asignado el equipo", "tiene asignado este equipo",
            "nombre del empleado asignado al equipo",
            "a quien esta asignado el equipo"
        });

        bool equipmentByEmployee = HasAnyPhrase(text, new[]
        {
            "equipos por empleado", "equipos de cada empleado",
            "equipos asignados a", "equipo asignado a",
            "equipos tiene el empleado", "equipos tiene un empleado",
            "equipos del empleado", "equipos de un empleado",
            "equipos de la nomina", "equipos por nomina"
        });

        // Estas consultas ya funcionan con Inventario; no romperlas
        // durante esta etapa de preparación.
        bool simpleAssignment = HasAnyPhrase(text, new[]
        {
            "equipos sin empleado asignado",
            "equipos no tienen empleado asignado",
            "equipos que no tienen empleado asignado",
            "equipos con empleado asignado",
            "equipos tienen empleado asignado", "equipos sin asignar",
            "equipos que tienen empleado asignado",
            "equipos no tienen empleado", "equipos sin empleado"
        });

        simpleAssignment = simpleAssignment || (
            equipmentTerm && !employeeHead &&
            HasAnyPhrase(text, new[]
            {
                "empleado asignado", "sin empleado", "sin asignar",
                "con empleado", "no tienen empleado"
            }) &&
            !HasAnyPhrase(text, new[]
            {
                "por empleado", "por nombre", "nombre del empleado",
                "nomina", "payroll", "que empleado", "quien"
            }));

        // Dos conteos independientes no forman una relación.
        if (Regex.IsMatch(text,
                @"\b(?:empleados|colaboradores|personal)\s+(?:y|e)\s+equipos\b|\bequipos\s+(?:y|e)\s+(?:empleados|colaboradores|personal)\b",
                RegexOptions.CultureInvariant) ||
            (equipmentTerm && employeeTerm &&
                Regex.IsMatch(text,
                    @"\b(?:y|e)\s+(?:cuantos|cuantas|total de|cuantos hay)\b",
                    RegexOptions.CultureInvariant) &&
                !followUp))
        {
            return new List<KnowledgeDomain> { employees, inventory };
        }

        // Un seguimiento de asignación simple desde Inventario no
        // necesita cambiar de granularidad al directorio de empleados.
        if (followUp && !reset && SameDomain(previousDomain, InventoryDomain) &&
            !detailTerm && !employeeHead &&
            HasAnyPhrase(text, new[] { "empleado asignado", "sin empleado", "sin asignar" }) &&
            !HasAnyPhrase(text, new[] { "nombre", "nomina", "payroll" }))
        {
            return Only(inventory);
        }

        bool phones = HasAnyPhrase(text, new[]
        {
            "telefono", "telefonos", "linea telefonica", "lineas telefonicas",
            "imei", "numero de telefono", "cuenta telefonica"
        });
        bool letters = HasAnyPhrase(text, new[]
        {
            "carta", "cartas", "carta responsiva", "cartas responsivas"
        });

        bool restrictedPhoneDetail = HasAnyPhrase(text, new[]
        {
            "numero de telefono", "numero telefonico", "imei",
            "cuenta telefonica", "account", "monto", "total de cuenta",
            "linea activa", "telefonos activos"
        });
        bool restrictedLetterDetail = HasAnyPhrase(text, new[]
        {
            "firmada", "firmadas", "firmado", "firmados", "enviada",
            "enviadas", "enviado", "enviados", "cerrada", "cerradas",
            "pendiente", "pendientes", "titular", "secundario",
            "fecha", "hoy", "ayer", "este mes", "mes pasado",
            "esta semana", "este ano"
        });

        if ((phones && restrictedPhoneDetail) ||
            (letters && restrictedLetterDetail))
        {
            return new List<KnowledgeDomain>();
        }

        bool employeePrevious = SameDomain(previousDomain, EmployeeDomain);
        bool detailPrevious = SameDomain(previousDomain, EquipmentDetailDomain);

        KnowledgeDomain? target = null;

        // Las preguntas sobre equipos concretos o su asignación se
        // resuelven con granularidad de equipo, no de empleado.
        if (employeeOfEquipment || equipmentByEmployee)
            target = detail;
        else if (employeeHead)
            target = employees;
        else if (simpleAssignment && !detailTerm && !phones && !letters)
            target = inventory;
        else if (detailTerm || (equipmentTerm && employeeTerm))
            target = detail;
        else if (employeeTerm)
            target = employees;

        // No confundir el total de registros de Telefonos/Cartas
        // con contadores de registros vinculados a equipos actuales.
        // Podrán consultarse cuando se añadan sus dominios propios.
        if (phones && !letters)
        {
            bool employeeCount = employeeHead &&
                HasAnyPhrase(text, new[]
                {
                    "tienen telefonos", "con telefonos", "sin telefonos",
                    "tienen telefono", "con telefono", "sin telefono",
                    "telefonos asignados"
                });
            bool detailCount = equipmentTerm && HasAnyPhrase(text, new[]
            {
                "con registro de telefono", "con registro de telefonia"
            });
            bool equipmentType = equipmentTerm && !employeeTerm &&
                HasAnyPhrase(text, new[] { "tipo telefono", "tipo telefonos", "tipo de equipo telefonos" });

            if (employeeCount)
                target = employees;
            else if (detailCount)
                target = detail;
            else if (equipmentType)
                target = inventory;
            else
                return new List<KnowledgeDomain>();
        }
        else if (letters && !phones)
        {
            bool equipmentLetterCount = equipmentTerm &&
                HasAnyPhrase(text, new[]
                {
                    "equipos con carta", "equipos con cartas",
                    "equipos sin carta", "equipos sin cartas",
                    "equipos tienen cartas", "equipos tienen carta"
                });
            if (equipmentLetterCount)
                target = detail;
            else
                return new List<KnowledgeDomain>();
        }
        else if (letters && phones)
            return new List<KnowledgeDomain>();

        // No heredar la identidad ni cambiar granularidad en una
        // referencia implícita a otro dominio.
        if (followUp && !reset && (employeePrevious || detailPrevious))
        {
            var previous = employeePrevious ? employees : detail;
            if (target is not null && !SameDomain(target.Id, previous.Id))
                return new List<KnowledgeDomain> { previous, target };

            if (target is null && (explicitInventory || generalInventory))
                return new List<KnowledgeDomain> { previous, inventory };

            return Only(previous);
        }

        if (followUp && !reset &&
            target is not null && !string.IsNullOrWhiteSpace(previousDomain) &&
            !SameDomain(target.Id, previousDomain) &&
            (SameDomain(target.Id, EmployeeDomain) ||
             SameDomain(target.Id, EquipmentDetailDomain)))
        {
            KnowledgeDomain? previous =
                SameDomain(previousDomain, InventoryDomain) ? inventory :
                SameDomain(previousDomain, MovementDomain) ? movements :
                SameDomain(previousDomain, RelatedDomain) ? related : null;

            if (previous is not null)
                return new List<KnowledgeDomain> { previous, target };
        }

        return target is null ? null : Only(target);
    }

    private static List<KnowledgeDomain> Only(KnowledgeDomain domain) =>
        new() { domain };

    private static bool SameDomain(string? actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static bool HasAnyPhrase(
        string normalizedText,
        IEnumerable<string> phrases) =>
        phrases.Any(phrase => ContainsPhrase(normalizedText, phrase));

    private static bool ContainsPhrase(string normalizedText, string phrase)
    {
        string normalizedPhrase = Normalize(phrase);

        if (string.IsNullOrWhiteSpace(normalizedPhrase))
            return false;

        return $" {normalizedText} ".Contains(
            $" {normalizedPhrase} ",
            StringComparison.Ordinal
        );
    }

    private static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        string decomposed = text.ToLowerInvariant()
            .Normalize(NormalizationForm.FormD);

        var builder = new StringBuilder();

        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        string normalized = builder.ToString().Normalize(NormalizationForm.FormC);

        return Regex.Replace(
            normalized,
            @"[^\p{L}\p{Nd}]+",
            " "
        ).Trim();
    }
}
