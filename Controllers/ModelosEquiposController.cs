using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Authorize]
[Route("api/equipos")]
public sealed class ModelosEquiposController(ModelosEquiposService service, ILogger<ModelosEquiposController> logger) : ControllerBase
{
    [HttpGet("dashboard")]
    [HttpGet("modelos")]
    public async Task<IActionResult> Summary(CancellationToken cancellationToken) =>
        Ok(new { success = true, data = Request.Query["inventario"] == "true"
            ? (object)await service.InventorySummary(cancellationToken) : await service.Summary() });

    [HttpGet("modelos/equipos")]
    public async Task<IActionResult> Details(CancellationToken cancellationToken)
    {
        var model = Request.Query["modelo"].FirstOrDefault() ?? "";
        var inventory = Request.Query["inventario"] == "true";
        if (string.IsNullOrWhiteSpace(model) && !(inventory && Request.Query.ContainsKey("modelo")))
            return BadRequest(new { success = false, error = "Se requiere el nombre del modelo." });
        try
        {
            if (inventory)
            {
                var type = Request.Query["tipo"].FirstOrDefault() ?? "";
                var brand = Request.Query["marca"].FirstOrDefault() ?? "";
                if (!Request.Query.ContainsKey("tipo") || !Request.Query.ContainsKey("marca") || new[] { model, type, brand }.Any(v => v.Length > 50))
                    return BadRequest(new { success = false, error = "Indica el tipo, la marca y el modelo (máximo 50 caracteres por campo)." });
                var rows = await service.InventoryDetails(model, type, brand, cancellationToken);
                return Ok(new { success = true, data = rows, total = rows.Length });
            }
            var data = await service.Details(model);
            return Ok(new { success = true, data, total = data.Count });
        }
        catch (System.Data.Common.DbException error)
        {
            logger.LogError(error, "Error consultando equipos por modelo");
            return StatusCode(500, new { success = false, error = "No se pudieron consultar los equipos del modelo." });
        }
    }
}
