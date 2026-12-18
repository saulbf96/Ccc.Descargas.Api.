using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Ccc.Descargas.Infrastructure.Seguridad;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Seguridad;

// ApiKey: en desarrollo en User Secrets, en el servidor cifrada con DPAPI
public sealed class SeguridadOptions
{
    public const string Seccion = "Seguridad";

    // set para poder reemplazarla ya descifrada
    [Required, MinLength(32)]
    public string ApiKey { get; set; } = string.Empty;

    // claves equivocadas por IP antes de bloquearla
    [Range(1, 1000)]
    public int IntentosFallidosMaximos { get; set; } = 10;

    // ventana para contar los intentos y tiempo de bloqueo
    [Range(1, 1440)]
    public int MinutosBloqueo { get; set; } = 15;

    // peticiones por minuto por IP (con o sin clave)
    [Range(1, 10000)]
    public int PeticionesPorMinuto { get; set; } = 60;

    // tamaño máximo del cuerpo de una petición
    [Range(256, 1048576)]
    public int BytesMaximosCuerpo { get; set; } = 4096;

    // días hacia atrás que se permiten en descargas manuales
    [Range(1, 3650)]
    public int DiasMaximosAtras { get; set; } = 90;
}

// descifra la ApiKey al cargar la configuración
internal sealed class DescifrarApiKey : IPostConfigureOptions<SeguridadOptions>
{
    public void PostConfigure(string? name, SeguridadOptions options) =>
        options.ApiKey = ProteccionDpapi.DescifrarSiAplica(options.ApiKey, "la ApiKey (Seguridad:ApiKey)");
}

// todos los endpoints piden X-Api-Key; una IP con muchas claves equivocadas queda bloqueada un rato
internal sealed class ApiKeyFilter(
    IOptions<SeguridadOptions> options,
    BloqueoIntentos bloqueo,
    ILogger<ApiKeyFilter> logger) : IAuthorizationFilter
{
    public const string Encabezado = "X-Api-Key";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "sin-ip";

        if (bloqueo.EstaBloqueada(ip, out var restante))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(restante.TotalSeconds)).ToString();
            context.Result = new StatusCodeResult(StatusCodes.Status429TooManyRequests);
            return;
        }

        var recibida = http.Request.Headers[Encabezado].ToString();
        if (SonIguales(recibida, options.Value.ApiKey))
        {
            bloqueo.Limpiar(ip);
            return;
        }

        var bloqueada = bloqueo.RegistrarFallo(ip);
        // nunca se registra la clave recibida
        logger.LogWarning("Acceso rechazado (401) desde {Ip} a {Metodo} {Ruta}: {Motivo}{Bloqueo}",
            ip, http.Request.Method, http.Request.Path.Value,
            string.IsNullOrEmpty(recibida) ? "sin X-Api-Key" : "X-Api-Key incorrecta",
            bloqueada ? "; IP bloqueada por exceso de intentos" : string.Empty);
        context.Result = new UnauthorizedResult();
    }

    // comparación en tiempo constante
    private static bool SonIguales(string recibida, string esperada) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(recibida)),
            SHA256.HashData(Encoding.UTF8.GetBytes(esperada)));
}
