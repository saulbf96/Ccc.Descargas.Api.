using System.ComponentModel.DataAnnotations;

namespace Ccc.Descargas.Application.Llamadas;

// sección DescargaAutomatica
public sealed class DescargaOptions
{
    public const string Seccion = "DescargaAutomatica";

    public bool Habilitada { get; init; } = true;

    // baja hasta ahora - MargenMinutos
    [Range(0, 180)]
    public int MargenMinutos { get; init; } = 15;

    // tramos adaptativos (ver TramosAdaptativos)
    [Range(1, 3600)]
    public int TramoInicialSegundos { get; init; } = 60;

    [Range(1, 3600)]
    public int TramoMinimoSegundos { get; init; } = 5;

    [Range(1, 3600)]
    public int TramoMaximoSegundos { get; init; } = 900;

    // llamadas por tramo: cerca de 1000 (lo máximo de CCC por petición) pero sin llenar la página
    [Range(100, 1000)]
    public int LlamadasObjetivoPorTramo { get; init; } = 900;

    // reintentos con el tramo a la mitad
    [Range(0, 6)]
    public int ReintentosReduciendo { get; init; } = 3;

    // tiempo máximo por turno
    [Range(1, 60)]
    public int MinutosPorTurno { get; init; } = 1;

    // cada cuánto se toma la foto de agentes
    [Range(1, 60)]
    public int MinutosEntreFotosAgentes { get; init; } = 5;

    // hora para cerrar el día anterior
    public TimeSpan HoraCierreDia { get; init; } = new(1, 0, 0);

    // repaso de las llamadas de ayer
    public bool RepasarDiaAnterior { get; init; } = true;

    // días máximos para cerrar hacia atrás
    [Range(1, 31)]
    public int DiasCierreAtras { get; init; } = 7;

    // al iniciar la aplicación, lo de llamadas anterior a las 00:00 de ese día ya no se baja (marcador y huecos viejos);
    // lo del día y los atrasos que salgan después sí se recuperan
    public bool DescartarAtrasoAlIniciar { get; init; } = true;

    // histórico: desde esta fecha sí se recupera (llamadas y tiempos de agentes), aunque se descarte el atraso al iniciar.
    // la primera vez de la cuenta queda como hueco [RecuperarDesde, 00:00 de hoy). null = solo desde hoy
    public DateTime? RecuperarDesde { get; init; }

    // ventana para lo atrasado de días anteriores (ej. 00:00 a 06:00); lo de hoy se recupera a cualquier hora.
    // las dos null = a cualquier hora (siempre que el vivo esté al día)
    public TimeSpan? HoraInicioAtrasados { get; init; }

    public TimeSpan? HoraFinAtrasados { get; init; }

    // true si a esta hora se pueden recuperar huecos de días anteriores
    public bool PermiteAtrasados(TimeSpan hora)
    {
        if (HoraInicioAtrasados is not { } inicio || HoraFinAtrasados is not { } fin)
        {
            return true;
        }

        // ventana que cruza la medianoche (ej. 22:00 a 06:00)
        return inicio <= fin ? hora >= inicio && hora < fin : hora >= inicio || hora < fin;
    }

    // atraso a partir del cual el frente en vivo salta a la hora actual y lo de en medio se recupera aparte
    [Range(15, 1440)]
    public int UmbralSaltoMinutos { get; init; } = 60;

    // el repaso vuelve a pedir lo que se bajó a menos de estos minutos de su hora (lo de después ya estaba completo)
    [Range(30, 1440)]
    public int VentanaRepasoMinutos { get; init; } = 120;

    // atraso para mandar correo
    [Range(5, 1440)]
    public int MinutosAtrasoAlerta { get; init; } = 60;

    // espera cuando está al día
    [Range(5, 600)]
    public int SegundosEsperaSinPendientes { get; init; } = 60;
}
