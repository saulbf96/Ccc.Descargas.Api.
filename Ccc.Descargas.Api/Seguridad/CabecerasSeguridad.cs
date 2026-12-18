using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Api.Seguridad;

// cabeceras de seguridad en todas las respuestas (también errores) y tope al tamaño del cuerpo
internal static class CabecerasSeguridad
{
    public static IApplicationBuilder UseCabecerasSeguridad(this IApplicationBuilder app, bool esDesarrollo)
    {
        var maximo = app.ApplicationServices.GetRequiredService<IOptions<SeguridadOptions>>().Value.BytesMaximosCuerpo;

        return app.Use(async (contexto, siguiente) =>
        {
            Aplicar(contexto, maximo, esDesarrollo);

            if (contexto.Request.ContentLength > maximo)
            {
                contexto.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            await siguiente(contexto);
        });
    }

    internal static void Aplicar(HttpContext contexto, long maximoCuerpo, bool esDesarrollo)
    {
        var tope = contexto.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (tope is { IsReadOnly: false })
        {
            tope.MaxRequestBodySize = maximoCuerpo;
        }

        // Swagger UI (solo en desarrollo) necesita scripts y estilos
        var esSwagger = esDesarrollo && contexto.Request.Path.StartsWithSegments("/swagger");

        contexto.Response.OnStarting(() =>
        {
            var h = contexto.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "accelerometer=(), camera=(), geolocation=(), microphone=(), payment=(), usb=()";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            h["Cache-Control"] = "no-store";
            h["Pragma"] = "no-cache";
            if (!esSwagger)
            {
                h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            }

            h.Remove("Server");
            h.Remove("X-Powered-By");
            return Task.CompletedTask;
        });
    }
}
