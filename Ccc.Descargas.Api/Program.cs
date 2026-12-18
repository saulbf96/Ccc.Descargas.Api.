using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Ccc.Descargas.Api.Seguridad;
using Ccc.Descargas.Api.Trabajos;
using Ccc.Descargas.Application;
using Ccc.Descargas.Application.Llamadas;
using Ccc.Descargas.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// en el servidor corre como servicio de Windows
builder.Host.UseWindowsService(opciones => opciones.ServiceName = "CccDescargas");

// sin cabecera Server: Kestrel
builder.WebHost.ConfigureKestrel(opciones => opciones.AddServerHeader = false);

// Add services to the container.
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

// sin al menos una clave no arranca
builder.Services.AddOptions<SeguridadOptions>()
    .Bind(builder.Configuration.GetSection(SeguridadOptions.Seccion))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<IPostConfigureOptions<SeguridadOptions>, DescifrarApiKey>();
builder.Services.AddSingleton<IValidateOptions<SeguridadOptions>, ValidarSeguridad>();
builder.Services.AddSingleton<BloqueoIntentos>();

// registro de cada acceso y retención de archivos
builder.Services.AddOptions<AuditoriaOptions>()
    .Bind(builder.Configuration.GetSection(AuditoriaOptions.Seccion))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<RegistroAccesos>();
builder.Services.AddHostedService<LimpiezaArchivosWorker>();

// límite de peticiones por IP, y las acciones manuales (llaman a CCC o mandan correo) de una en una
var seguridad = builder.Configuration.GetSection(SeguridadOptions.Seccion).Get<SeguridadOptions>() ?? new SeguridadOptions();
builder.Services.AddRateLimiter(opciones =>
{
    opciones.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    opciones.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
        RateLimitPartition.GetFixedWindowLimiter(
            contexto.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = seguridad.PeticionesPorMinuto,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    opciones.AddConcurrencyLimiter(LimitesPeticiones.AccionManual, limite =>
    {
        limite.PermitLimit = 1;
        limite.QueueLimit = 0;
    });
    opciones.OnRejected = (contexto, _) =>
    {
        contexto.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };
});

// errores como ProblemDetails, sin detalles internos
builder.Services.AddProblemDetails();

// descarga automática
builder.Services.AddOptions<DescargaOptions>()
    .Bind(builder.Configuration.GetSection(DescargaOptions.Seccion))
    .ValidateDataAnnotations()
    .Validate(o => o.TramoMinimoSegundos <= o.TramoInicialSegundos && o.TramoInicialSegundos <= o.TramoMaximoSegundos,
        "DescargaAutomatica: debe cumplirse TramoMinimoSegundos <= TramoInicialSegundos <= TramoMaximoSegundos.")
    .ValidateOnStart();
builder.Services.AddSingleton<EstadoDescargas>();
builder.Services.AddHostedService<DescargaAutomaticaWorker>();

// correos de inicio y fin del día
builder.Services.AddOptions<ResumenDiarioOptions>()
    .Bind(builder.Configuration.GetSection(ResumenDiarioOptions.Seccion))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddHostedService<ResumenDiarioWorker>();

builder.Services.AddControllers(opciones => opciones.Filters.Add<ApiKeyFilter>())
    .AddJsonOptions(opciones =>
    {
        // enums como texto
        opciones.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        // campos que no existen en la petición = 400
        opciones.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        // el 400 no muestra mensajes internos del lector JSON
        opciones.AllowInputFormatterExceptionMessages = false;
    });
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(opciones =>
{
    // 3.0: la versión que mejor leen ZAP y otros escáneres
    opciones.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
    opciones.AddDocumentTransformer((documento, _, _) =>
    {
        // X-Api-Key en Swagger
        documento.Components ??= new OpenApiComponents();
        documento.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        documento.Components.SecuritySchemes[ApiKeyFilter.Encabezado] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = ApiKeyFilter.Encabezado,
            Description = "Clave de la API (Seguridad:ApiKey o Seguridad:Claves:<nombre>)",
        };
        documento.Security ??= [];
        documento.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(ApiKeyFilter.Encabezado, documento)] = [],
    });
    return Task.CompletedTask;
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseRegistroAccesos();
app.UseExceptionHandler();
if (!app.Environment.IsDevelopment())
{
    // solo aplica cuando la petición llega por HTTPS
    app.UseHsts();
}

app.UseCabecerasSeguridad(app.Environment.IsDevelopment());
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(opciones => opciones.SwaggerEndpoint("/openapi/v1.json", "Ccc.Descargas API v1"));
}

app.UseHttpsRedirection();

app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();

// salud para revisar tras publicar: sin X-Api-Key y sin datos internos (en el sitio propio de IIS: https://10.80.16.6:8443/api/salud)
app.MapGet("/api/salud", () => Results.Ok(new { estado = "ok" })).ExcludeFromDescription();

app.Run();
