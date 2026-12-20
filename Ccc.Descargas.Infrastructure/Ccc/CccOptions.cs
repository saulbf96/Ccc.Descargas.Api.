using System.ComponentModel.DataAnnotations;

namespace Ccc.Descargas.Infrastructure.Ccc;

// sección Ccc, las SecretKey van en User Secrets o variables de entorno
public sealed class CccOptions
{
    public const string Seccion = "Ccc";

    [Range(5, 600)]
    public int TimeoutSegundos { get; init; } = 120;

    // reintentos cuando CCC está ocupado (101)
    [Range(0, 60)]
    public int ReintentosOcupado { get; init; } = 10;

    [Range(1, 600)]
    public int EsperaOcupadoSegundos { get; init; } = 30;

    public const string CarrilPorCuenta = "Cuenta";
    public const string CarrilPorPlataforma = "Plataforma";

    // Cuenta: cada cuenta su fila de peticiones; Plataforma: una fila para todas las cuentas de esa plataforma (como antes)
    [Required, RegularExpression("(?i)^(Cuenta|Plataforma)$", ErrorMessage = "Ccc:CarrilPor debe ser Cuenta o Plataforma.")]
    public string CarrilPor { get; init; } = CarrilPorCuenta;

    // peticiones a la vez en cada carril (CCC responde 101 con más de 2-3 de la misma cuenta)
    [Range(1, 3)]
    public int ConsultasPorCarril { get; init; } = 1;

    [MinLength(1)]
    public Dictionary<string, CuentaCccOptions> Cuentas { get; init; } = [];
}

public sealed class CuentaCccOptions
{
    [Required]
    public string Nombre { get; init; } = string.Empty;

    [Required, Url]
    public string BaseUrl { get; init; } = string.Empty;

    [Required]
    public string Username { get; init; } = string.Empty;

   

    // set para reemplazarla descifrada
    [Required]
    public string SecretKey { get; set; } = string.Empty;


}