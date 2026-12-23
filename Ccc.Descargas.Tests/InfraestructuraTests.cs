using System.Text.Json;
using Ccc.Descargas.Api.Controllers;
using Ccc.Descargas.Api.Seguridad;
using Ccc.Descargas.Application.Llamadas;
using Ccc.Descargas.Infrastructure.Ccc;
using Ccc.Descargas.Infrastructure.Reportes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Tests;

public class CccLlamadaMapperTests
{
    [Theory]
    [InlineData("ref_str_PRED_28102026", "ref_str_PRED")]
    [InlineData("ref_str_SMS_01112026", "ref_str_SMS")]
    [InlineData("ref_str_CLIENTE_12345678", "ref_str_CLIENTE_12345678")]   // 12345678 no es fecha (mes 34)
    [InlineData("ref_str_TEL_1", "ref_str_TEL_1")]
    [InlineData("ref_str_CURP", "ref_str_CURP")]
    public void Quita_la_fecha_del_nombre_solo_si_es_una_fecha_valida(string campo, string columna) =>
        Assert.Equal(columna, CccLlamadaMapper.NombreColumna(campo));

    private static Ccc.Descargas.Domain.Llamadas.Llamada Mapear(string extra, int clientId = 200929) =>
        CccLlamadaMapper.Mapear(JsonDocument.Parse($$"""
            {
              "call_id": 123, "call_direction": "outbound", "campaign_id": 5, "agent": "Ana",
              "callerid_number": "0055", "called_number": "55", "answer_state": "ANSWERED",
              "duration_secs": 30, "duration_mins": "0.5000", "start_datetime": "2026-10-29 12:01:02",
              "answer_datetime": null, "ref_str_PRED_28102026": "suceptible 1", "ref_str_SALDO_TOTAL": ""
              {{extra}}
            }
            """).RootElement, clientId);

    [Fact]
    public void Mapea_campos_fijos_y_los_ref_str_sin_columna_no_se_guardan()
    {
        var l = Mapear("");

        Assert.Equal(123, l.CallId);
        Assert.Equal("0055", l.CallerIdNumber);   // conserva ceros a la izquierda
        Assert.Equal(0.5m, l.DurationMins);
        Assert.Equal(new DateTime(2026, 10, 29, 12, 1, 2), l.StartDatetime);
        Assert.Null(l.AnswerDatetime);
        Assert.Empty(l.DatosLead);
        Assert.Null(l.CamposExtraJson);
    }

    [Fact]
    public void Un_campo_nuevo_va_a_campos_extra_pero_un_ref_str_sin_columna_no()
    {
        var l = Mapear(""", "ref_str_NUEVO_CAMPO": "x", "campo_nuevo_ccc": 7""");

        Assert.DoesNotContain("ref_str_", l.CamposExtraJson);
        Assert.Contains("campo_nuevo_ccc", l.CamposExtraJson);
        Assert.DoesNotContain("ref_str_NUEVO_CAMPO", l.DatosLead.Keys);
    }

    [Fact]
    public void Las_cuentas_con_ref_str_pedidos_los_conservan_en_su_columna()
    {
        var sem = Mapear(""", "ref_str_IDUNICO": "A1", "ref_str_NOMBRE": "x" """, 2520);
        Assert.Equal("A1", Assert.Single(sem.DatosLead).Value);
        Assert.Null(sem.CamposExtraJson);

        var consu = Mapear(""", "ref_str_NOMBRE_28102026": "x", "ref_str_CLV": "" """, 2812);
        Assert.Equal("x", consu.DatosLead["ref_str_NOMBRE"]);
        Assert.Equal("", consu.DatosLead["ref_str_CLV"]);   // el SP lo convierte en NULL
        Assert.Null(consu.CamposExtraJson);
    }

    [Fact]
    public void Una_tipificacion_va_en_columnas()
    {
        var l = Mapear(""", "dispositions": [{"175981": [{"disp_id": 91751, "list_disp_id": 14242, "name": "Cobranza", "text": "Llamar después", "input_type": "select"}]}]""");

        Assert.Equal("175981", l.Tipificacion!.Clave);
        Assert.Equal(91751, l.Tipificacion.DispId);
        Assert.Equal("Llamar después", l.Tipificacion.Text);
        Assert.Null(l.Dispositions);
    }

    [Fact]
    public void Varias_tipificaciones_guardan_tambien_el_arreglo_completo()
    {
        var l = Mapear(""", "dispositions": [{"1": [{"disp_id": 1}]}, {"2": [{"disp_id": 2}]}]""");

        Assert.Equal(1, l.Tipificacion!.DispId);
        Assert.NotNull(l.Dispositions);
    }

    [Fact]
    public void Una_tipificacion_con_formato_desconocido_se_guarda_tal_cual()
    {
        var l = Mapear(""", "dispositions": ["texto raro"]""");

        Assert.Null(l.Tipificacion);
        Assert.Equal("""["texto raro"]""", l.Dispositions);
    }
}

public class ReporteTxtTests
{
    [Fact]
    public async Task Escribe_en_la_carpeta_de_la_cuenta_un_archivo_por_dia_y_agrega_lineas()
    {
        var carpeta = Path.Combine(Path.GetTempPath(), "ccc-reportes-" + Guid.NewGuid());
        try
        {
            var reporte = new ReporteTxt(Options.Create(new ReportesOptions { Carpeta = carpeta }), new CuentasFake(Datos.Consu), TimeProvider.System);
            var hora = new DateTime(2026, 10, 30, 10, 0, 0);
            var ok = new RegistroTramo("2812", "CONSU", TipoDescarga.Llamadas, hora, hora.AddMinutes(15).AddSeconds(-1), 60,
                OrigenDescarga.Automatica, true, 8, 7876, 7876, 0, hora.AddMinutes(75), hora.AddMinutes(80), "12 tramo(s)");
            var error = ok with { Exitosa = false, Mensaje = "Intermitencia de red" };

            await reporte.EscribirTramoAsync(ok, default);
            await reporte.EscribirTramoAsync(error, default);

            var archivo = Path.Combine(carpeta, "CONSU_2812", $"CONSU_2812_{DateTime.Now:yyyy-MM-dd}.txt");
            var lineas = await File.ReadAllLinesAsync(archivo);
            Assert.StartsWith("Cuenta 2812", lineas[0]);
            Assert.Contains("OK       LLAMADAS 30/10 10:00:00-10:14:59  |  7,876 llamadas", lineas[2]);
            Assert.Contains("12 tramo(s)", lineas[2]);
            Assert.Contains("ERROR", lineas[3]);
            Assert.Contains("Intermitencia de red  |  se reintenta en el siguiente turno", lineas[3]);
        }
        finally
        {
            if (Directory.Exists(carpeta))
            {
                Directory.Delete(carpeta, recursive: true);
            }
        }
    }
}

public class ApiKeyFilterTests
{
    private const string Clave = "una-clave-de-prueba-de-mas-de-32-caracteres!!";

    private static readonly SeguridadOptions Opciones = new() { ApiKey = Clave, IntentosFallidosMaximos = 3, MinutosBloqueo = 15 };

    private static ApiKeyFilter Filtro(BloqueoIntentos? bloqueo = null) =>
        new(Options.Create(Opciones), bloqueo ?? new BloqueoIntentos(Options.Create(Opciones), TimeProvider.System),
            NullLogger<ApiKeyFilter>.Instance);

    private static IActionResult? Probar(string? encabezado, ApiKeyFilter? filtro = null, string ip = "10.0.0.1")
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(ip);
        if (encabezado is not null)
        {
            http.Request.Headers[ApiKeyFilter.Encabezado] = encabezado;
        }

        var contexto = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        (filtro ?? Filtro()).OnAuthorization(contexto);
        return contexto.Result;
    }

    [Fact]
    public void Sin_clave_responde_401() => Assert.IsType<UnauthorizedResult>(Probar(null));

    [Fact]
    public void Con_clave_incorrecta_responde_401() => Assert.IsType<UnauthorizedResult>(Probar("otra"));

    [Fact]
    public void Con_la_clave_correcta_deja_pasar() => Assert.Null(Probar(Clave));

    [Fact]
    public void Muchas_claves_equivocadas_bloquean_la_IP_aunque_despues_mande_la_correcta()
    {
        var filtro = Filtro();
        for (var i = 0; i < Opciones.IntentosFallidosMaximos; i++)
        {
            Assert.IsType<UnauthorizedResult>(Probar("mala", filtro));
        }

        var bloqueada = Assert.IsType<StatusCodeResult>(Probar(Clave, filtro));
        Assert.Equal(StatusCodes.Status429TooManyRequests, bloqueada.StatusCode);

        // otra IP no se ve afectada
        Assert.Null(Probar(Clave, filtro, ip: "10.0.0.2"));
    }
}

public class BloqueoIntentosTests
{
    private sealed class Reloj(DateTimeOffset inicio) : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = inicio;

        public override DateTimeOffset GetUtcNow() => Ahora;
    }

    private static (BloqueoIntentos Bloqueo, Reloj Reloj) Crear()
    {
        var reloj = new Reloj(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
        var opciones = Options.Create(new SeguridadOptions { ApiKey = new string('x', 32), IntentosFallidosMaximos = 3, MinutosBloqueo = 15 });
        return (new BloqueoIntentos(opciones, reloj), reloj);
    }

    [Fact]
    public void Se_bloquea_al_llegar_al_maximo_y_se_desbloquea_al_pasar_el_tiempo()
    {
        var (bloqueo, reloj) = Crear();
        Assert.False(bloqueo.RegistrarFallo("ip"));
        Assert.False(bloqueo.RegistrarFallo("ip"));
        Assert.True(bloqueo.RegistrarFallo("ip"));
        Assert.True(bloqueo.EstaBloqueada("ip", out var restante));
        Assert.Equal(TimeSpan.FromMinutes(15), restante);

        reloj.Ahora += TimeSpan.FromMinutes(15);
        Assert.False(bloqueo.EstaBloqueada("ip", out _));
        // vuelve a empezar la cuenta
        Assert.False(bloqueo.RegistrarFallo("ip"));
    }

    [Fact]
    public void Los_fallos_viejos_fuera_de_la_ventana_no_cuentan()
    {
        var (bloqueo, reloj) = Crear();
        bloqueo.RegistrarFallo("ip");
        bloqueo.RegistrarFallo("ip");
        reloj.Ahora += TimeSpan.FromMinutes(16);
        Assert.False(bloqueo.RegistrarFallo("ip"));
        Assert.False(bloqueo.EstaBloqueada("ip", out _));
    }

    [Fact]
    public void Una_clave_correcta_limpia_los_fallos()
    {
        var (bloqueo, _) = Crear();
        bloqueo.RegistrarFallo("ip");
        bloqueo.RegistrarFallo("ip");
        bloqueo.Limpiar("ip");
        Assert.False(bloqueo.RegistrarFallo("ip"));
    }
}

public class CabecerasSeguridadTests
{
    [Fact]
    public void Pone_el_tope_del_cuerpo_en_la_peticion()
    {
        var http = new DefaultHttpContext();
        var tope = new TopeCuerpo();
        http.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>(tope);
        CabecerasSeguridad.Aplicar(http, 4096, esDesarrollo: false);
        Assert.Equal(4096, tope.MaxRequestBodySize);
    }

    private sealed class TopeCuerpo : Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;

        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }
}

public class ValidacionEntradasTests
{
    private static readonly DateTime Ahora = new(2026, 12, 14, 10, 30, 0);

    [Fact]
    public void Rango_valido_pasa() =>
        Assert.Null(DescargasController.ValidarRango(Ahora.AddHours(-2), Ahora.AddHours(-1), Ahora, 90));

    [Theory]
    [InlineData(-1, -2)]          // hasta antes de desde
    [InlineData(-30, -1)]         // más de 24 h
    [InlineData(-24 * 91, -24 * 91 + 1)]   // más de 90 días atrás
    [InlineData(1, 2)]            // en el futuro
    public void Rangos_invalidos_se_rechazan(int horasDesde, int horasHasta) =>
        Assert.NotNull(DescargasController.ValidarRango(Ahora.AddHours(horasDesde), Ahora.AddHours(horasHasta), Ahora, 90));

    [Theory]
    [InlineData(0, true)]
    [InlineData(-90, true)]
    [InlineData(-91, false)]
    [InlineData(1, false)]
    [InlineData(-3000, false)]
    public void Dia_de_tiempos_dentro_del_rango(int dias, bool valido)
    {
        var hoy = DateOnly.FromDateTime(Ahora);
        Assert.Equal(valido, AgentesController.ValidarDia(hoy.AddDays(dias), hoy, 90) is null);
    }
}

public class MensajeParaClienteTests
{
    [Theory]
    [InlineData("No se pudo guardar en la base de datos: Violation of UNIQUE KEY constraint 'UQ_x' (guardar página 3)",
        "No se pudo guardar en la base de datos (detalle en la bitácora y el log)")]
    [InlineData("Error inesperado: Object reference not set (bajar)", "Error inesperado (detalle en la bitácora y el log)")]
    [InlineData("CCC rechazó la consulta (HTTP 400): CCC respondió HTTP 400: {\"msg\":\"x\"} (página 1)",
        "CCC rechazó la consulta (HTTP 400) (detalle en la bitácora y el log)")]
    [InlineData("CCC tardó demasiado en responder (timeout) (página 2)", "CCC tardó demasiado en responder (timeout) (página 2)")]
    public void Oculta_detalles_internos(string mensaje, string esperado) =>
        Assert.Equal(esperado, DescargarLlamadasService.MensajeParaCliente(mensaje));

    [Fact]
    public void Los_mensajes_de_Explicar_se_reconocen()
    {
        var mensaje = DescargarLlamadasService.Explicar(new InvalidOperationException("detalle interno"), "bajar");
        Assert.DoesNotContain("detalle interno", DescargarLlamadasService.MensajeParaCliente(mensaje));
    }
}

public class CarrilesCccTests
{
    private static readonly Ccc.Descargas.Domain.Cuentas.CuentaCcc Cuenta2520 = new("2520", "BAZ SEM", "api.ccc.uno");
    private static readonly Ccc.Descargas.Domain.Cuentas.CuentaCcc Cuenta2586 = new("2586", "BAZ MOV", "api.ccc.uno");

    private static CarrilesCcc Crear(string carrilPor, int consultas = 1) =>
        new(Options.Create(new CccOptions { CarrilPor = carrilPor, ConsultasPorCarril = consultas }));

    [Fact]
    public async Task Por_cuenta_dos_cuentas_de_la_misma_plataforma_entran_a_la_vez()
    {
        var carriles = Crear(CccOptions.CarrilPorCuenta);
        using var a = await carriles.EntrarAsync(Cuenta2520, default);
        var b = carriles.EntrarAsync(Cuenta2586, default);
        Assert.True(b.IsCompletedSuccessfully);
        (await b).Dispose();
    }

    [Fact]
    public async Task Por_cuenta_la_misma_cuenta_espera_su_turno()
    {
        var carriles = Crear(CccOptions.CarrilPorCuenta);
        var a = await carriles.EntrarAsync(Cuenta2520, default);
        var b = carriles.EntrarAsync(Cuenta2520, default);
        Assert.False(b.IsCompleted);
        a.Dispose();
        (await b.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }

    [Fact]
    public async Task Por_plataforma_las_cuentas_de_la_misma_plataforma_hacen_fila()
    {
        var carriles = Crear("plataforma");
        var a = await carriles.EntrarAsync(Cuenta2520, default);
        var b = carriles.EntrarAsync(Cuenta2586, default);
        Assert.False(b.IsCompleted);
        a.Dispose();
        (await b.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }

    [Fact]
    public async Task Con_dos_consultas_por_carril_entran_dos_de_la_misma_cuenta_y_la_tercera_espera()
    {
        var carriles = Crear(CccOptions.CarrilPorCuenta, consultas: 2);
        using var a = await carriles.EntrarAsync(Cuenta2520, default);
        using var b = await carriles.EntrarAsync(Cuenta2520, default);
        var c = carriles.EntrarAsync(Cuenta2520, default);
        Assert.False(c.IsCompleted);
        b.Dispose();
        (await c.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }

    [Fact]
    public async Task Liberar_dos_veces_no_abre_un_lugar_de_mas()
    {
        var carriles = Crear(CccOptions.CarrilPorCuenta);
        var a = await carriles.EntrarAsync(Cuenta2520, default);
        a.Dispose();
        a.Dispose();
        using var b = await carriles.EntrarAsync(Cuenta2520, default);
        Assert.False(carriles.EntrarAsync(Cuenta2520, default).IsCompleted);
    }

    [Theory]
    [InlineData("Cuenta", true)]
    [InlineData("plataforma", true)]
    [InlineData("Servidor", false)]
    public void CarrilPor_solo_acepta_Cuenta_o_Plataforma(string valor, bool valido)
    {
        var o = new CccOptions { CarrilPor = valor, Cuentas = new() { ["2520"] = new() { Nombre = "x", BaseUrl = "https://api.ccc.uno", Username = "u", SecretKey = "s" } } };
        var errores = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
        var ok = System.ComponentModel.DataAnnotations.Validator.TryValidateObject(o, new(o), errores, validateAllProperties: true);
        Assert.Equal(valido, ok);
    }
}
