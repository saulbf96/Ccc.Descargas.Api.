using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text;
using Ccc.Descargas.Infrastructure.Reportes;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Seguridad;

// sección Auditoria: registro de accesos y retención de archivos
public sealed class AuditoriaOptions
{
    public const string Seccion = "Auditoria";

    // carpeta del registro de accesos; vacía = "accesos" junto a la carpeta de reportes
    public string? CarpetaAccesos { get; init; }

    // días que se guardan los accesos y los reportes .txt (PCI DSS 10.5.1: al menos 12 meses)
    [Range(365, 3650)]
    public int DiasRetencion { get; init; } = 365;
}

// rutas de las carpetas de reportes y accesos
internal static class RutasArchivos
{
    public static string Reportes(ReportesOptions reportes) =>
        Path.IsPathRooted(reportes.Carpeta) ? reportes.Carpeta : Path.Combine(AppContext.BaseDirectory, reportes.Carpeta);

    public static string Accesos(AuditoriaOptions auditoria, ReportesOptions reportes)
    {
        if (!string.IsNullOrWhiteSpace(auditoria.CarpetaAccesos))
        {
            return Path.IsPathRooted(auditoria.CarpetaAccesos)
                ? auditoria.CarpetaAccesos
                : Path.Combine(AppContext.BaseDirectory, auditoria.CarpetaAccesos);
        }

        var padre = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Reportes(reportes))) ?? AppContext.BaseDirectory;
        return Path.Combine(padre, "accesos");
    }
}

// una línea por petición en accesos_yyyy-MM-dd.txt: fecha, IP, método, ruta, estado, clave usada (nombre, nunca el valor) y ms
internal sealed class RegistroAccesos(
    IOptions<AuditoriaOptions> auditoria,
    IOptions<ReportesOptions> reportes,
    TimeProvider timeProvider,
    ILogger<RegistroAccesos> logger)
{
    public const string ClaveItem = "Ccc.Descargas.Clave";
    public const string Encabezados = "FECHA\tIP\tMETODO\tRUTA\tESTADO\tCLAVE\tMS";

    private readonly SemaphoreSlim candado = new(1, 1);

    public string Carpeta => RutasArchivos.Accesos(auditoria.Value, reportes.Value);

    public static void MarcarClave(HttpContext http, string nombre) => http.Items[ClaveItem] = nombre;

    public async Task EscribirAsync(HttpContext http, int estado, long milisegundos)
    {
        var ahora = timeProvider.GetLocalNow();
        var linea = Linea(ahora, http, estado, milisegundos);

        await candado.WaitAsync();
        try
        {
            var carpeta = Carpeta;
            Directory.CreateDirectory(carpeta);
            var archivo = Path.Combine(carpeta, $"accesos_{ahora:yyyy-MM-dd}.txt");
            var texto = File.Exists(archivo) ? linea + Environment.NewLine : Encabezados + Environment.NewLine + linea + Environment.NewLine;
            await File.AppendAllTextAsync(archivo, texto, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // la petición sigue; la falla queda en el log de la aplicación
            logger.LogError(ex, "No se pudo escribir el registro de accesos en {Carpeta}", Carpeta);
        }
        finally
        {
            candado.Release();
        }
    }

    internal static string Linea(DateTimeOffset fecha, HttpContext http, int estado, long milisegundos)
    {
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "sin-ip";
        var ruta = Limpiar(http.Request.PathBase.Value + http.Request.Path.Value + http.Request.QueryString.Value, 400);
        var clave = http.Items.TryGetValue(ClaveItem, out var c) && c is string nombre ? nombre : "-";
        return $"{fecha:yyyy-MM-ddTHH:mm:ss.fffzzz}\t{ip}\t{Limpiar(http.Request.Method, 10)}\t{ruta}\t{estado}\t{clave}\t{milisegundos}";
    }

    // sin tabuladores, saltos ni caracteres de control (que nadie pueda inventar líneas)
    internal static string Limpiar(string? texto, int maximo)
    {
        if (string.IsNullOrEmpty(texto))
        {
            return "-";
        }

        var limpio = new StringBuilder(Math.Min(texto.Length, maximo));
        foreach (var ch in texto.AsSpan(0, Math.Min(texto.Length, maximo)))
        {
            limpio.Append(char.IsControl(ch) ? '?' : ch);
        }

        return limpio.ToString();
    }
}

internal static class RegistroAccesosExtensions
{
    // va primero: ve el estado final de todo (401, 429, 413, 500...)
    public static IApplicationBuilder UseRegistroAccesos(this IApplicationBuilder app)
    {
        var registro = app.ApplicationServices.GetRequiredService<RegistroAccesos>();
        return app.Use(async (contexto, siguiente) =>
        {
            var inicio = Stopwatch.GetTimestamp();
            var fallo = false;
            try
            {
                await siguiente(contexto);
            }
            catch
            {
                fallo = true;
                throw;
            }
            finally
            {
                var ms = (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;
                await registro.EscribirAsync(contexto, fallo ? StatusCodes.Status500InternalServerError : contexto.Response.StatusCode, ms);
            }
        });
    }
}
