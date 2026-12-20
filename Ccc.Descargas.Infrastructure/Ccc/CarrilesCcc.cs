using System.Collections.Concurrent;
using Ccc.Descargas.Domain.Cuentas;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Infrastructure.Ccc;

// carriles de peticiones a CCC: por cuenta (cada cuenta su fila) o por plataforma (una fila para todas las de esa plataforma).
// CCC limita las peticiones simultáneas por cuenta (code 101); medido el 20/12/2026: 3 cuentas de CCC1 a la vez sin 101,
// y con más de 2-3 de la misma cuenta responde 101
internal sealed class CarrilesCcc(IOptions<CccOptions> options)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> carriles = new(StringComparer.OrdinalIgnoreCase);

    public Task<IDisposable> EntrarAsync(CuentaCcc cuenta, CancellationToken cancellationToken) =>
        EntrarAsync(Llave(cuenta, options.Value.CarrilPor), cancellationToken);

    public static string Llave(CuentaCcc cuenta, string carrilPor) =>
        string.Equals(carrilPor, CccOptions.CarrilPorPlataforma, StringComparison.OrdinalIgnoreCase)
            ? $"plataforma:{cuenta.Plataforma}"
            : $"cuenta:{cuenta.ClientId}";

    private async Task<IDisposable> EntrarAsync(string llave, CancellationToken cancellationToken)
    {
        var lugares = options.Value.ConsultasPorCarril;
        var carril = carriles.GetOrAdd(llave, _ => new SemaphoreSlim(lugares, lugares));
        await carril.WaitAsync(cancellationToken);
        return new Salida(carril);
    }

    private sealed class Salida(SemaphoreSlim carril) : IDisposable
    {
        private int liberado;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref liberado, 1) == 0)
            {
                carril.Release();
            }
        }
    }
}
