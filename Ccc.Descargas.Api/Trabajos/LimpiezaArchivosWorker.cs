using Ccc.Descargas.Api.Seguridad;
using Ccc.Descargas.Infrastructure.Reportes;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Trabajos;

// una vez al día borra los accesos y reportes .txt con más de Auditoria:DiasRetencion días
internal sealed class LimpiezaArchivosWorker(
    IOptions<AuditoriaOptions> auditoria,
    IOptions<ReportesOptions> reportes,
    TimeProvider timeProvider,
    ILogger<LimpiezaArchivosWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24), timeProvider);
        try
        {
            do
            {
                Limpiar();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void Limpiar()
    {
        var limite = timeProvider.GetUtcNow().UtcDateTime.AddDays(-auditoria.Value.DiasRetencion);
        var accesos = BorrarAntiguos(RutasArchivos.Accesos(auditoria.Value, reportes.Value), "accesos_*.txt", false, limite);
        var txt = BorrarAntiguos(RutasArchivos.Reportes(reportes.Value), "*.txt", true, limite);
        if (accesos + txt > 0)
        {
            logger.LogInformation("Retención: borrados {Accesos} archivos de accesos y {Reportes} reportes de más de {Dias} días",
                accesos, txt, auditoria.Value.DiasRetencion);
        }
    }

    // solo archivos que coinciden con el patrón y cuya última escritura es anterior al límite
    internal static int BorrarAntiguos(string carpeta, string patron, bool recursivo, DateTime limiteUtc)
    {
        if (!Directory.Exists(carpeta))
        {
            return 0;
        }

        var borrados = 0;
        var opcion = recursivo ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (var archivo in Directory.EnumerateFiles(carpeta, patron, opcion))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(archivo) < limiteUtc)
                {
                    File.Delete(archivo);
                    borrados++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // se intenta otra vez mañana
            }
        }

        return borrados;
    }
}
