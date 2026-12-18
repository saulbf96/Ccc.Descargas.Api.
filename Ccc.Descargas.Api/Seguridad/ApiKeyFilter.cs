using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ccc.Descargas.Infrastructure.Seguridad;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Seguridad;

// claves de acceso: en desarrollo en User Secrets, en el servidor cifradas con DPAPI
public sealed class SeguridadOptions
{
    public const string Seccion = "Seguridad";

    // nombre con el que aparece la clave compartida en el registro de accesos
    public const string NombreClaveCompartida = "principal";

    // clave compartida (opcional si hay Claves); set para poder reemplazarla ya descifrada
    public string ApiKey { get; set; } = string.Empty;

    // una clave por persona o sistema (Seguridad:Claves:<nombre>): el registro de accesos dice quién entró
    public Dictionary<string, string> Claves { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // claves equivocadas por IP antes de bloquearla
    [Range(1, 1000)]
    public int IntentosFallidosMaximos { get; set; } = 10;

    // ventana para contar los intentos y tiempo de bloqueo (PCI DSS 8.3.4: al menos 30 minutos)
    [Range(1, 1440)]
    public int MinutosBloqueo { get; set; } = 30;

    // peticiones por minuto por IP (con o sin clave)
    [Range(1, 10000)]
    public int PeticionesPorMinuto { get; set; } = 60;

    // tamaño máximo del cuerpo de una petición
    [Range(256, 1048576)]
    public int BytesMaximosCuerpo { get; set; } = 4096;

    // días hacia atrás que se permiten en descargas manuales
    [Range(1, 3650)]
    public int DiasMaximosAtras { get; set; } = 90;

    // todas las claves válidas con su nombre
    public IEnumerable<(string Nombre, string Clave)> TodasLasClaves()
    {
        if (!string.IsNullOrEmpty(ApiKey))
        {
            yield return (NombreClaveCompartida, ApiKey);
        }

        foreach (var (nombre, clave) in Claves)
        {
            yield return (nombre, clave);
        }
    }
}

// al menos una clave; todas de 32 caracteres o más, distintas y con nombre simple (sin mostrar valores)
internal sealed partial class ValidarSeguridad : IValidateOptions<SeguridadOptions>
{
    public ValidateOptionsResult Validate(string? name, SeguridadOptions o)
    {
        var errores = new List<string>();
        var claves = o.TodasLasClaves().ToList();

        if (claves.Count == 0)
        {
            errores.Add("Falta al menos una clave: Seguridad:ApiKey o Seguridad:Claves:<nombre>.");
        }

        foreach (var (nombre, clave) in claves)
        {
            if (clave.Length < 32)
            {
                errores.Add($"La clave '{nombre}' debe tener al menos 32 caracteres.");
            }
        }

        foreach (var nombre in o.Claves.Keys)
        {
            if (!NombreValido().IsMatch(nombre))
            {
                errores.Add($"Nombre de clave no válido: usar letras, números, punto, guion o guion bajo (máximo 40).");
            }
            else if (string.Equals(nombre, SeguridadOptions.NombreClaveCompartida, StringComparison.OrdinalIgnoreCase))
            {
                errores.Add($"El nombre '{SeguridadOptions.NombreClaveCompartida}' está reservado para Seguridad:ApiKey.");
            }
        }

        if (claves.Select(c => c.Clave).Distinct(StringComparer.Ordinal).Count() != claves.Count)
        {
            errores.Add("Hay dos claves con el mismo valor: cada persona o sistema necesita la suya.");
        }

        return errores.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errores);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,40}$")]
    private static partial Regex NombreValido();
}

// descifra las claves al cargar la configuración
internal sealed class DescifrarApiKey : IPostConfigureOptions<SeguridadOptions>
{
    public void PostConfigure(string? name, SeguridadOptions options)
    {
        options.ApiKey = ProteccionDpapi.DescifrarSiAplica(options.ApiKey, "la ApiKey (Seguridad:ApiKey)");
        foreach (var nombre in options.Claves.Keys.ToList())
        {
            options.Claves[nombre] = ProteccionDpapi.DescifrarSiAplica(options.Claves[nombre], $"la clave Seguridad:Claves:{nombre}");
        }
    }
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
            RegistroAccesos.MarcarClave(http, "(ip bloqueada)");
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(restante.TotalSeconds)).ToString();
            context.Result = new StatusCodeResult(StatusCodes.Status429TooManyRequests);
            return;
        }

        var recibida = http.Request.Headers[Encabezado].ToString();
        var nombre = Identificar(recibida, options.Value);
        if (nombre is not null)
        {
            bloqueo.Limpiar(ip);
            RegistroAccesos.MarcarClave(http, nombre);
            return;
        }

        var bloqueada = bloqueo.RegistrarFallo(ip);
        var motivo = string.IsNullOrEmpty(recibida) ? "sin X-Api-Key" : "X-Api-Key incorrecta";
        RegistroAccesos.MarcarClave(http, string.IsNullOrEmpty(recibida) ? "(sin clave)" : "(incorrecta)");
        // nunca se registra la clave recibida
        logger.LogWarning("Acceso rechazado (401) desde {Ip} a {Metodo} {Ruta}: {Motivo}{Bloqueo}",
            ip, http.Request.Method, http.Request.Path.Value, motivo,
            bloqueada ? "; IP bloqueada por exceso de intentos" : string.Empty);
        context.Result = new UnauthorizedResult();
    }

    // nombre de la clave que coincide, o null; compara contra todas en tiempo constante
    internal static string? Identificar(string recibida, SeguridadOptions opciones)
    {
        if (string.IsNullOrEmpty(recibida))
        {
            return null;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(recibida));
        string? encontrada = null;
        foreach (var (nombre, clave) in opciones.TodasLasClaves())
        {
            if (CryptographicOperations.FixedTimeEquals(hash, SHA256.HashData(Encoding.UTF8.GetBytes(clave))))
            {
                encontrada ??= nombre;
            }
        }

        return encontrada;
    }
}
