using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Authorize]
[Route("api/notificaciones")]
public sealed class NotificacionesController(InventarioDbContext db, NotificacionesDescartadasStore dismissals,
    ILogger<NotificacionesController> logger) : ControllerBase
{
    private int? CurrentAdministratorId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        if (CurrentAdministratorId is not int administratorId)
            return Unauthorized(new { success = false, error = "No se pudo identificar al administrador de la sesión." });

        var notifications = await CurrentNotifications(cancellationToken);
        var dismissed = await dismissals.GetForUserAsync(administratorId, cancellationToken);
        var active = notifications.Where(item => !dismissed.Contains(item.id)).ToArray();
        return Ok(new { success = true, data = new { items = active.Take(50), total = active.Length } });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Dismiss(string id, CancellationToken cancellationToken)
    {
        if (CurrentAdministratorId is not int administratorId)
            return Unauthorized(new { success = false, error = "No se pudo identificar al administrador de la sesión." });
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200)
            return BadRequest(new { success = false, error = "El identificador de notificación no es válido." });

        if ((await dismissals.GetForUserAsync(administratorId, cancellationToken)).Contains(id))
            return Ok(new { success = true });

        var activeIds = (await CurrentNotifications(cancellationToken)).Select(item => item.id).ToHashSet(StringComparer.Ordinal);
        if (!activeIds.Contains(id))
            return NotFound(new { success = false, error = "La notificación ya no está activa." });

        await dismissals.DismissAsync(administratorId, id, cancellationToken);

        return Ok(new { success = true });
    }

    [HttpDelete]
    public async Task<IActionResult> DismissAll(CancellationToken cancellationToken)
    {
        if (CurrentAdministratorId is not int administratorId)
            return Unauthorized(new { success = false, error = "No se pudo identificar al administrador de la sesión." });

        var ids = (await CurrentNotifications(cancellationToken)).Select(item => item.id)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
            return Ok(new { success = true, data = new { descartadas = 0 } });

        var dismissedCount = await dismissals.DismissManyAsync(administratorId, ids, cancellationToken);

        return Ok(new { success = true, data = new { descartadas = dismissedCount } });
    }

    private async Task<List<CartasService.Notification>> CurrentNotifications(CancellationToken cancellationToken)
    {
        var items = new List<CartasService.Notification>();
        
        var cards = db.cartas_responsivas.AsNoTracking().Where(c => c.estado != "CERRADA")
            .OrderByDescending(c => c.id).AsAsyncEnumerable();
        await foreach (var card in cards.WithCancellation(cancellationToken))
        {
            CartasService.Notification[] notifications;
            try
            {
             
                notifications = CartasService.PendingNotifications(card).ToArray();
            }
            catch (CartaException exception)
            {
                logger.LogWarning("Carta {CartaId}, equipo {ServiceTag}: notificaciones requieren revisión. {Reason}",
                    card.id, card.service_tag, exception.Message);
                notifications = new[] { new CartasService.Notification(
                    $"carta-responsiva-{card.id}-revision", "carta_responsiva", "Cartas responsivas",
                    "Carta requiere revisión",
                    $"Carta #{card.id} · Equipo: {card.service_tag} · No se pueden determinar sus pendientes por datos inconsistentes. {exception.Message}",
                    "REVISION", $"/cartas-responsivas?carta={card.id}") };
            }
            items.AddRange(notifications);
        }

        return items;
    }
}
