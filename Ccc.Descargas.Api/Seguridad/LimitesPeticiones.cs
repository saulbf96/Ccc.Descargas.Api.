namespace Ccc.Descargas.Api.Seguridad;

// nombres de las políticas de rate limiting
internal static class LimitesPeticiones
{
    // acciones manuales que llaman a CCC o mandan correo: una a la vez en toda la API
    public const string AccionManual = "accion-manual";
}
