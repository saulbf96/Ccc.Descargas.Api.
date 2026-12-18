using Ccc.Descargas.Api.Seguridad;
using Ccc.Descargas.Api.Trabajos;
using Ccc.Descargas.Infrastructure.Reportes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Tests;

public class ClavesPorNombreTests
{
    private const string Compartida = "clave-compartida-de-prueba-con-mas-de-32-caracteres";
    private const string DeSaul = "clave-de-saul-de-prueba-con-mas-de-32-caracteres!!";

    private static SeguridadOptions Opciones() => new()
    {
        ApiKey = Compartida,
        Claves = new(StringComparer.OrdinalIgnoreCase) { ["saul"] = DeSaul },
    };

    private static (IActionResult? Resultado, object? Clave) Probar(string? encabezado, SeguridadOptions o)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.9");
        if (encabezado is not null)
        {
            http.Request.Headers[ApiKeyFilter.Encabezado] = encabezado;
        }

        var filtro = new ApiKeyFilter(Options.Create(o), new BloqueoIntentos(Options.Create(o), TimeProvider.System),
            NullLogger<ApiKeyFilter>.Instance);
        var contexto = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        filtro.OnAuthorization(contexto);
        http.Items.TryGetValue(RegistroAccesos.ClaveItem, out var clave);
        return (contexto.Result, clave);
    }

    [Fact]
    public void La_clave_con_nombre_deja_pasar_y_queda_su_nombre()
    {
        var (resultado, clave) = Probar(DeSaul, Opciones());
        Assert.Null(resultado);
        Assert.Equal("saul", clave);
    }

    [Fact]
    public void La_clave_compartida_queda_como_principal()
    {
        var (resultado, clave) = Probar(Compartida, Opciones());
        Assert.Null(resultado);
        Assert.Equal(SeguridadOptions.NombreClaveCompartida, clave);
    }

    [Fact]
    public void Solo_claves_con_nombre_sin_ApiKey_tambien_funciona()
    {
        var o = Opciones();
        o.ApiKey = string.Empty;
        Assert.Null(Probar(DeSaul, o).Resultado);
        Assert.IsType<UnauthorizedResult>(Probar(Compartida, o).Resultado);
    }

    [Theory]
    [InlineData(null, "(sin clave)")]
    [InlineData("otra", "(incorrecta)")]
    public void Un_rechazo_queda_marcado_sin_guardar_lo_recibido(string? encabezado, string esperado)
    {
        var (resultado, clave) = Probar(encabezado, Opciones());
        Assert.IsType<UnauthorizedResult>(resultado);
        Assert.Equal(esperado, clave);
    }

    [Fact]
    public void El_bloqueo_por_defecto_es_de_30_minutos() => Assert.Equal(30, new SeguridadOptions().MinutosBloqueo);

    [Fact]
    public void Configuracion_valida_pasa() => Assert.True(new ValidarSeguridad().Validate(null, Opciones()).Succeeded);

    [Fact]
    public void Sin_ninguna_clave_no_arranca() => Assert.True(new ValidarSeguridad().Validate(null, new SeguridadOptions()).Failed);

    [Theory]
    [InlineData("saul", "corta")]
    [InlineData("con espacio", "clave-valida-de-prueba-con-mas-de-32-caracteres")]
    [InlineData("principal", "clave-valida-de-prueba-con-mas-de-32-caracteres")]
    [InlineData("otro", Compartida)]
    public void Claves_mal_configuradas_no_arrancan(string nombre, string clave)
    {
        var o = Opciones();
        o.Claves[nombre] = clave;
        var resultado = new ValidarSeguridad().Validate(null, o);
        Assert.True(resultado.Failed);
        // el mensaje nunca trae el valor de una clave
        Assert.DoesNotContain(clave, resultado.FailureMessage, StringComparison.Ordinal);
    }
}

public class RegistroAccesosTests
{
    private sealed class Reloj(DateTimeOffset ahora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ahora.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("mx", TimeSpan.FromHours(-6), "mx", "mx");
    }

    [Fact]
    public void La_linea_trae_fecha_ip_ruta_estado_clave_y_ms_sin_caracteres_de_control()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.5");
        http.Request.Method = "GET";
        http.Request.PathBase = "/CccDescargas";
        http.Request.Path = "/api/cuentas/ping";
        http.Request.QueryString = new QueryString("?x=a%0Ab");
        RegistroAccesos.MarcarClave(http, "saul");

        var linea = RegistroAccesos.Linea(new DateTimeOffset(2026, 12, 18, 21, 5, 33, 123, TimeSpan.FromHours(-6)), http, 200, 35);

        Assert.Equal("2026-12-18T21:05:33.123-06:00\t10.0.0.5\tGET\t/CccDescargas/api/cuentas/ping?x=a%0Ab\t200\tsaul\t35", linea);
        Assert.Equal("a?b", RegistroAccesos.Limpiar("a\nb", 10));
        Assert.Equal("a?b", RegistroAccesos.Limpiar("a\tb", 10));
    }

    [Fact]
    public async Task Escribe_un_archivo_por_dia_con_encabezado()
    {
        var carpeta = Path.Combine(Path.GetTempPath(), "ccc-accesos-" + Guid.NewGuid().ToString("N"));
        try
        {
            var registro = new RegistroAccesos(
                Options.Create(new AuditoriaOptions { CarpetaAccesos = carpeta }),
                Options.Create(new ReportesOptions()),
                new Reloj(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(-6))),
                NullLogger<RegistroAccesos>.Instance);
            var http = new DefaultHttpContext();
            http.Request.Method = "GET";
            http.Request.Path = "/api/salud";

            await registro.EscribirAsync(http, 200, 1);
            await registro.EscribirAsync(http, 200, 2);

            var lineas = await File.ReadAllLinesAsync(Path.Combine(carpeta, "accesos_2026-12-18.txt"));
            Assert.Equal(3, lineas.Length);
            Assert.Equal(RegistroAccesos.Encabezados, lineas[0]);
            Assert.EndsWith("\t200\t-\t2", lineas[2]);
        }
        finally
        {
            if (Directory.Exists(carpeta)) Directory.Delete(carpeta, true);
        }
    }

    [Fact]
    public void Sin_carpeta_configurada_va_junto_a_reportes()
    {
        var reportes = new ReportesOptions { Carpeta = Path.Combine(Path.GetTempPath(), "Logs", "CccDescargas", "reportes") };
        Assert.Equal(Path.Combine(Path.GetTempPath(), "Logs", "CccDescargas", "accesos"),
            RutasArchivos.Accesos(new AuditoriaOptions(), reportes));
    }
}

public class RetencionArchivosTests
{
    [Fact]
    public void Borra_solo_los_viejos_que_coinciden_con_el_patron()
    {
        var carpeta = Path.Combine(Path.GetTempPath(), "ccc-retencion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(carpeta, "sub"));
        try
        {
            var viejo = Path.Combine(carpeta, "accesos_2025-01-01.txt");
            var nuevo = Path.Combine(carpeta, "accesos_2026-12-18.txt");
            var otro = Path.Combine(carpeta, "otro.log");
            var viejoSub = Path.Combine(carpeta, "sub", "accesos_2025-01-02.txt");
            foreach (var f in new[] { viejo, nuevo, otro, viejoSub })
            {
                File.WriteAllText(f, "x");
            }

            var hace400 = DateTime.UtcNow.AddDays(-400);
            File.SetLastWriteTimeUtc(viejo, hace400);
            File.SetLastWriteTimeUtc(otro, hace400);
            File.SetLastWriteTimeUtc(viejoSub, hace400);

            var borrados = LimpiezaArchivosWorker.BorrarAntiguos(carpeta, "accesos_*.txt", false, DateTime.UtcNow.AddDays(-365));

            Assert.Equal(1, borrados);
            Assert.False(File.Exists(viejo));
            Assert.True(File.Exists(nuevo));
            Assert.True(File.Exists(otro));
            Assert.True(File.Exists(viejoSub));

            Assert.Equal(1, LimpiezaArchivosWorker.BorrarAntiguos(carpeta, "*.txt", true, DateTime.UtcNow.AddDays(-365)));
            Assert.False(File.Exists(viejoSub));
        }
        finally
        {
            Directory.Delete(carpeta, true);
        }
    }

    [Fact]
    public void Carpeta_que_no_existe_no_falla() =>
        Assert.Equal(0, LimpiezaArchivosWorker.BorrarAntiguos(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "*.txt", true, DateTime.UtcNow));
}
