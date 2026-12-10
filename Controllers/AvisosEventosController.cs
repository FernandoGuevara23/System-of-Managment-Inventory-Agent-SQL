using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.Models;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Authorize]
[Route("api/avisos-eventos")]
public sealed class AvisosEventosController(AvisosEventosStore store) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("activos")]
    public async Task<IActionResult> GetActive(CancellationToken cancellationToken)
    {
        var avisos = await store.GetAllAsync(cancellationToken);
        return Ok(new { success = true, data = avisos.Where(aviso => aviso.Activo).OrderBy(aviso => aviso.Fecha).ToArray() });
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        var avisos = await store.GetAllAsync(cancellationToken);
        return Ok(new { success = true, data = avisos });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AvisoEventoRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var autor = User.FindFirstValue(ClaimTypes.Name)?.Trim();
            if (string.IsNullOrWhiteSpace(autor)) return Unauthorized(new { success = false, error = "No se pudo identificar al usuario de la sesión." });
            var aviso = await store.CreateAsync(request, autor, cancellationToken);
            return Created($"/api/avisos-eventos/{aviso.Id}", new { success = true, data = aviso });
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { success = false, error = exception.Message });
        }
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] AvisoEventoRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var aviso = await store.UpdateAsync(id, request, cancellationToken);
            return aviso is null
                ? NotFound(new { success = false, error = "El aviso ya no existe." })
                : Ok(new { success = true, data = aviso });
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { success = false, error = exception.Message });
        }
    }

    [HttpPut("{id:guid}/estado")]
    public async Task<IActionResult> SetActive(Guid id, [FromBody] AvisoEventoEstadoRequest request, CancellationToken cancellationToken)
    {
        var aviso = await store.SetActiveAsync(id, request.Activo, cancellationToken);
        return aviso is null
            ? NotFound(new { success = false, error = "El aviso ya no existe." })
            : Ok(new { success = true, data = aviso });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        return await store.DeleteAsync(id, cancellationToken)
            ? Ok(new { success = true })
            : NotFound(new { success = false, error = "El aviso ya no existe." });
    }
}
