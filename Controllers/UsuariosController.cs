using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.Contracts;
using TRG2._0_VNET.Models;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Route("api/usuarios")]
public sealed class UsuariosController(IUsuarioRepository usuarios, WerkzeugPasswordHasher passwords) : ControllerBase
{
    private static string? Text(JsonElement body, string key) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private ObjectResult Error(int status, string message) => StatusCode(status, new { success = false, error = message });

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var data = (await usuarios.ListAsync()).Select(UsuarioDto.From).ToArray();
        return Ok(new { success = true, data, total = data.Length });
    }

    [HttpGet("{id:int:min(0)}")]
    public async Task<IActionResult> Get(int id)
    {
        var usuario = await usuarios.FindAsync(id);
        return usuario is null ? Error(404, "Usuario no encontrado") : Ok(new { success = true, data = UsuarioDto.From(usuario) });
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] JsonElement body)
    {
        var username = Text(body, "username");
        var password = Text(body, "password");
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            return Error(400, "Se requieren username y password");
        var usuario = await usuarios.FindAsync(username);
        if (usuario is null || !passwords.Verify(password, usuario.Password_Hash))
            return Error(401, "Credenciales inválidas");
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, usuario.Id.ToString()),
            new Claim(ClaimTypes.Name, usuario.UserName)
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = false, AllowRefresh = true });
        return Ok(new { success = true, message = "Login exitoso", data = UsuarioDto.From(usuario) });
    }

    [HttpGet("session")]
    public async Task<IActionResult> Session()
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || string.IsNullOrEmpty(User.Identity?.Name))
            return Error(401, "No hay sesión activa");
        var usuario = await usuarios.FindAsync(id);
        if (usuario is null)
        {
            await HttpContext.SignOutAsync();
            return Error(401, "Sesión inválida");
        }
        return Ok(new { success = true, data = UsuarioDto.From(usuario) });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync();
        return Ok(new { success = true, message = "Sesión cerrada correctamente" });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] JsonElement body)
    {
        var username = Text(body, "username");
        var password = Text(body, "password");
        var nombre = Text(body, "Nombre_Completo");
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password) || string.IsNullOrEmpty(nombre))
            return Error(400, "Se requieren usuario, nombre completo y contraseña");
        username = username.Trim(); nombre = nombre.Trim();
        if (username.Length is 0 or > 50) return Error(400, "El usuario es obligatorio y no puede exceder 50 caracteres");
        if (nombre.Length is 0 or > 150) return Error(400, "El nombre completo es obligatorio y no puede exceder 150 caracteres");
        if (password.EnumerateRunes().Count() < 6) return Error(400, "La contraseña debe tener al menos 6 caracteres");
        if (await usuarios.FindAsync(username) is not null) return Error(400, "El usuario ya existe");
        var now = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
        var usuario = new Administrador { UserName = username, Nombre_Completo = nombre,
            Password_Hash = passwords.Hash(password), Fecha_Creacion = now, Fecha_Actualizacion = now };
        try { await usuarios.SaveAsync(usuario, create: true); }
        catch (UsuarioConflictException) { return Error(400, "El usuario ya existe"); }
        return StatusCode(201, new { success = true, message = "Usuario creado exitosamente", data = UsuarioDto.From(usuario) });
    }

    [HttpPut("{username}")]
    public async Task<IActionResult> Update(string username, [FromBody] JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return Error(400, "No se proporcionaron datos para actualizar");
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var usuarioActualId))
            return Error(401, "No hay sesión activa");
        var usuario = await usuarios.FindAsync(usuarioActualId);
        if (usuario is null) return Error(401, "La cuenta ya no existe");
        if (!string.Equals(username, usuario.UserName, StringComparison.OrdinalIgnoreCase))
            return Error(403, "Solo puedes cambiar tu propia contraseña");
        if (body.EnumerateObject().Any(property => property.Name != "password"))
            return Error(400, "Solo se permite cambiar la contraseña");
        var password = Text(body, "password");
        if (password is null || password.EnumerateRunes().Count() < 6)
            return Error(400, "La contraseña debe tener al menos 6 caracteres");
        usuario.Password_Hash = passwords.Hash(password);
        usuario.Fecha_Actualizacion = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
        await usuarios.SaveAsync(usuario);
        return Ok(new { success = true, message = "Contraseña actualizada correctamente", data = UsuarioDto.From(usuario) });
    }

    [HttpDelete("{id:int:min(0)}")]
    public IActionResult Delete(int id) => Error(403, "No se permite eliminar cuentas desde esta opción.");

    [HttpPut("{id:int:min(0)}/cambiar-contraseña")]
    public async Task<IActionResult> ChangePassword(int id, [FromBody] JsonElement body)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var usuarioActualId))
            return Error(401, "No hay sesión activa");
        if (id != usuarioActualId)
            return Error(403, "Solo puedes cambiar tu propia contraseña");
        var password = Text(body, "nuevaContraseña");
        if (string.IsNullOrEmpty(password)) password = Text(body, "nueva_contraseña");
        if (password is null || password.Trim().EnumerateRunes().Count() < 6)
            return Error(400, "La contraseña debe tener al menos 6 caracteres");
        var usuario = await usuarios.FindAsync(usuarioActualId);
        if (usuario is null) return Error(401, "La cuenta ya no existe");
        usuario.Password_Hash = passwords.Hash(password);
        usuario.Fecha_Actualizacion = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
        await usuarios.SaveAsync(usuario);
        return Ok(new { success = true, message = "Contraseña actualizada correctamente" });
    }

    [HttpPut("{id:int:min(0)}/cambiar-nombre")]
    public async Task<IActionResult> ChangeName(int id, [FromBody] JsonElement body)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var usuarioActualId))
            return Error(401, "No hay sesión activa");
        if (id != usuarioActualId)
            return Error(403, "Solo puedes cambiar el nombre de tu propia cuenta");

        var nombre = Text(body, "nombreCompleto")?.Trim();
        if (string.IsNullOrEmpty(nombre) || nombre.Length > 150)
            return Error(400, "El nombre completo es obligatorio y no puede exceder 150 caracteres");

        var usuario = await usuarios.FindAsync(usuarioActualId);
        if (usuario is null) return Error(401, "La cuenta ya no existe");
        usuario.Nombre_Completo = nombre;
        usuario.Fecha_Actualizacion = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
        await usuarios.SaveAsync(usuario);
        return Ok(new { success = true, message = "Nombre actualizado correctamente", data = UsuarioDto.From(usuario) });
    }
}
