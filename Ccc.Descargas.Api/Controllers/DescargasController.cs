using System.ComponentModel.DataAnnotations;
using Ccc.Descargas.Api.Seguridad;
using Ccc.Descargas.Application.Agentes;
using Ccc.Descargas.Application.Llamadas;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Controllers;

[ApiController]
[Route("api/descargas")]
[EnableRateLimiting(LimitesPeticiones.AccionManual)]
public sealed class DescargasController(
    DescargarLlamadasService descargarLlamadas,
    IOptions<SeguridadOptions> seguridad,
    TimeProvider timeProvider) : ControllerBase
{
    // descarga las llamadas de una cuenta en un rango (máximo 24 h), no mueve el avance
    [HttpPost]
    [ProducesResponseType<ResultadoDescarga>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Descargar(SolicitudDescarga solicitud, CancellationToken cancellationToken)
    {
        var desde = solicitud.Desde!.Value;
        var hasta = solicitud.Hasta!.Value;

        var error = ValidarRango(desde, hasta, timeProvider.GetLocalNow().DateTime, seguridad.Value.DiasMaximosAtras);
        if (error is not null)
        {
            return ValidationProblem(detail: error);
        }

        var resultado = await descargarLlamadas.DescargarRangoAsync(solicitud.ClientId, desde, hasta, cancellationToken);
        if (resultado is null)
        {
            return NotFound();
        }

        // sin mensajes internos (SQL, excepciones, texto de CCC): el detalle queda en la bitácora
        var tramos = resultado.Tramos
            .Select(t => t with { Mensaje = DescargarLlamadasService.MensajeParaCliente(t.Mensaje) })
            .ToList();
        return Ok(resultado with { Tramos = tramos });
    }

    internal static string? ValidarRango(DateTime desde, DateTime hasta, DateTime ahora, int diasMaximosAtras)
    {
        if (hasta <= desde)
        {
            return "Hasta debe ser mayor que Desde.";
        }

        if (hasta - desde > DescargarLlamadasService.RangoMaximoManual)
        {
            // máximo 24 horas por consulta
            return $"El rango máximo por petición es de {DescargarLlamadasService.RangoMaximoManual.TotalHours} horas.";
        }

        if (desde < ahora.Date.AddDays(-diasMaximosAtras))
        {
            return $"Desde no puede ser anterior a {diasMaximosAtras} días atrás.";
        }

        if (desde > ahora)
        {
            return "Desde no puede estar en el futuro.";
        }

        return null;
    }
}

public sealed class SolicitudDescarga
{
    // número de cuenta CCC (ej. 2520)
    [Required, RegularExpression(@"^\d{1,10}$", ErrorMessage = "ClientId debe ser el número de la cuenta.")]
    public string ClientId { get; init; } = string.Empty;

    [Required]
    public DateTime? Desde { get; init; }

    // Hasta no se incluye: 10:00 a 11:00 = 10:00:00 a 10:59:59
    [Required]
    public DateTime? Hasta { get; init; }
}

[ApiController]
[Route("api/agentes")]
[EnableRateLimiting(LimitesPeticiones.AccionManual)]
public sealed class AgentesController(
    DescargarAgentesService agentes,
    IOptions<SeguridadOptions> seguridad,
    TimeProvider timeProvider) : ControllerBase
{
    // foto de estatus de los agentes
    [HttpPost("{clientId:regex(^\\d{{1,10}}$)}/foto")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Foto(string clientId, CancellationToken cancellationToken)
    {
        var cuenta = agentes.ObtenerCuenta(clientId);
        if (cuenta is null)
        {
            return NotFound();
        }

        var (tiempos, estatus) = await agentes.TomarFotoAsync(cuenta, OrigenDescarga.Manual, cancellationToken);
        return Ok(new { tiempos, estatus });
    }

    // vuelve a bajar los tiempos de un día
    [HttpPost("{clientId:regex(^\\d{{1,10}}$)}/tiempos/{dia}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Tiempos(string clientId, DateOnly dia, CancellationToken cancellationToken)
    {
        var error = ValidarDia(dia, DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime), seguridad.Value.DiasMaximosAtras);
        if (error is not null)
        {
            return ValidationProblem(detail: error);
        }

        var cuenta = agentes.ObtenerCuenta(clientId);
        if (cuenta is null)
        {
            return NotFound();
        }

        return Ok(await agentes.CerrarDiaAsync(cuenta, dia, OrigenDescarga.Manual, cancellationToken));
    }

    internal static string? ValidarDia(DateOnly dia, DateOnly hoy, int diasMaximosAtras)
    {
        if (dia > hoy)
        {
            return "El día no puede estar en el futuro.";
        }

        return dia < hoy.AddDays(-diasMaximosAtras)
            ? $"El día no puede ser anterior a {diasMaximosAtras} días atrás."
            : null;
    }
}
