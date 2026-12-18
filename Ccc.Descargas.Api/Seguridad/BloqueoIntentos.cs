using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Seguridad;

// cuenta las claves equivocadas por IP y bloquea la IP al pasar el máximo (en memoria)
internal sealed class BloqueoIntentos(IOptions<SeguridadOptions> options, TimeProvider timeProvider)
{
    // tope de IPs distintas en memoria, para que no crezca sin fin
    private const int MaximoIps = 10_000;

    private sealed class Registro
    {
        public int Fallos;
        public DateTimeOffset InicioVentana;
        public DateTimeOffset? BloqueadaHasta;
    }

    private readonly ConcurrentDictionary<string, Registro> registros = new();

    public bool EstaBloqueada(string ip, out TimeSpan restante)
    {
        restante = TimeSpan.Zero;
        if (!registros.TryGetValue(ip, out var registro))
        {
            return false;
        }

        lock (registro)
        {
            var ahora = timeProvider.GetUtcNow();
            if (registro.BloqueadaHasta is { } hasta && hasta > ahora)
            {
                restante = hasta - ahora;
                return true;
            }

            return false;
        }
    }

    // regresa true si con este fallo la IP queda bloqueada
    public bool RegistrarFallo(string ip)
    {
        var o = options.Value;
        var ahora = timeProvider.GetUtcNow();
        var ventana = TimeSpan.FromMinutes(o.MinutosBloqueo);

        if (registros.Count >= MaximoIps)
        {
            Purgar(ahora, ventana);
        }

        var registro = registros.GetOrAdd(ip, _ => new Registro { InicioVentana = ahora });
        lock (registro)
        {
            if (registro.BloqueadaHasta is { } hasta && hasta <= ahora)
            {
                registro.BloqueadaHasta = null;
                registro.Fallos = 0;
                registro.InicioVentana = ahora;
            }

            if (ahora - registro.InicioVentana > ventana)
            {
                registro.Fallos = 0;
                registro.InicioVentana = ahora;
            }

            registro.Fallos++;
            if (registro.Fallos >= o.IntentosFallidosMaximos && registro.BloqueadaHasta is null)
            {
                registro.BloqueadaHasta = ahora + ventana;
                return true;
            }

            return false;
        }
    }

    public void Limpiar(string ip) => registros.TryRemove(ip, out _);

    private void Purgar(DateTimeOffset ahora, TimeSpan ventana)
    {
        foreach (var (ip, registro) in registros)
        {
            lock (registro)
            {
                var vencida = registro.BloqueadaHasta is { } hasta ? hasta <= ahora : ahora - registro.InicioVentana > ventana;
                if (vencida)
                {
                    registros.TryRemove(ip, out _);
                }
            }
        }
    }
}
