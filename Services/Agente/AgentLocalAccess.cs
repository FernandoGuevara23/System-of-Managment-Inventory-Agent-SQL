using System.Linq;
using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TRG2._0_VNET.Services.Agente;

public static class AgentLocalAccess
{
    public const string PolicyName = "AgentLocalLookup";

    // IDs de las cuentas administrativas existentes (NameIdentifier).
    // NO son los Payroll de los empleados que se desean consultar.
    public static bool IsAllowed(
     ClaimsPrincipal user,
     IConfiguration configuration)
    {
        return user.Identity?.IsAuthenticated == true &&
            int.TryParse(
                user.FindFirstValue(ClaimTypes.NameIdentifier),
                out int id
            ) &&
            id > 0;
    }

    public static IServiceCollection AddAgentLocalLookup(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddAuthorization(options =>
        {
            options.AddPolicy(PolicyName, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => IsAllowed(context.User, configuration)));
        });
        services.AddScoped<LocalLookupExecutor>();
        services.AddScoped<LocalLookupService>();
        return services;
    }
}
