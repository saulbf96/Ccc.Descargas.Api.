using System.Data;
using Ccc.Descargas.Application.Abstractions;
using Ccc.Descargas.Application.Llamadas;
using Ccc.Descargas.Domain.Llamadas;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace Ccc.Descargas.Infrastructure.Persistencia;

// guarda llamadas con el SP de la cuenta (@OPCION 1)
internal sealed class LlamadaRepository(IOptions<BaseDatosOptions> options) : ILlamadaRepository
{
    public async Task<(int Insertadas, int Actualizadas)> GuardarAsync(IReadOnlyList<Llamada> llamadas, CancellationToken cancellationToken)
    {
        var clientId = llamadas[0].ClientId;
        if (llamadas.Any(l => l.ClientId != clientId))
        {
            throw new InvalidOperationException("Un lote solo puede traer llamadas de una cuenta.");
        }

        // nombre del SP de la lista fija de cuentas
        var tablaCuenta = ProcedimientoCuenta.Tabla(clientId);

        return await ProcedimientoCuenta.EjecutarAsync(options.Value, tablaCuenta, ProcedimientoCuenta.GuardarLlamadas,
            p => p.Add(new SqlParameter("@Llamadas", SqlDbType.Structured)
            {
                TypeName = tablaCuenta.TipoLlamadas,
                Value = CrearTablaLlamadas(llamadas, tablaCuenta.ColumnasLead),
            }),
            ProcedimientoCuenta.LeerConteosAsync, cancellationToken);
    }

    // mismo orden que TT_LLAMADAS_CCC_<cuenta>
    private static DataTable CrearTablaLlamadas(IReadOnlyList<Llamada> llamadas, IReadOnlyList<string> columnasLead)
    {
        var tabla = new DataTable();
        tabla.Columns.Add("call_id", typeof(long));
        tabla.Columns.Add("campaign_type", typeof(string));
        tabla.Columns.Add("campaign_name", typeof(string));
        tabla.Columns.Add("agent", typeof(string));
        tabla.Columns.Add("callerid_number", typeof(string));
        tabla.Columns.Add("called_number", typeof(string));
        tabla.Columns.Add("destination", typeof(string));
        tabla.Columns.Add("answer_state", typeof(string));
        tabla.Columns.Add("amd_status", typeof(string));
        tabla.Columns.Add("hangup_reason", typeof(string));
        tabla.Columns.Add("duration_secs", typeof(int));
        tabla.Columns.Add("duration_mins", typeof(decimal));
        tabla.Columns.Add("bill_time", typeof(decimal));
        tabla.Columns.Add("bill_rate", typeof(decimal));
        tabla.Columns.Add("bill_cost", typeof(decimal));
        tabla.Columns.Add("start_datetime", typeof(DateTime));
        tabla.Columns.Add("hangup_datetime", typeof(DateTime));
        tabla.Columns.Add("attempts", typeof(int));
        tabla.Columns.Add("disp_name", typeof(string));
        tabla.Columns.Add("disp_text", typeof(string));
        tabla.Columns.Add("dispositions", typeof(string));
        foreach (var columna in columnasLead)
        {
            tabla.Columns.Add(columna, typeof(string));
        }
        tabla.Columns.Add("CAMPOS_EXTRA", typeof(string));

        foreach (var l in llamadas)
        {
            var fila = tabla.NewRow();
            fila["call_id"] = l.CallId;
            fila["campaign_type"] = Nulo(l.CampaignType);
            fila["campaign_name"] = Nulo(l.CampaignName);
            fila["agent"] = Nulo(l.Agent);
            fila["callerid_number"] = l.CallerIdNumber;
            fila["called_number"] = l.CalledNumber;
            fila["destination"] = Nulo(l.Destination);
            fila["answer_state"] = l.AnswerState;
            fila["amd_status"] = Nulo(l.AmdStatus);
            fila["hangup_reason"] = Nulo(l.HangupReason);
            fila["duration_secs"] = l.DurationSecs;
            fila["duration_mins"] = Nulo(l.DurationMins);
            fila["bill_time"] = Nulo(l.BillTime);
            fila["bill_rate"] = Nulo(l.BillRate);
            fila["bill_cost"] = Nulo(l.BillCost);
            fila["start_datetime"] = l.StartDatetime;
            fila["hangup_datetime"] = Nulo(l.HangupDatetime);
            fila["attempts"] = Nulo(l.Attempts);

            if (l.Tipificacion is { } t)
            {
                fila["disp_name"] = Nulo(t.Name);
                fila["disp_text"] = Nulo(t.Text);
            }
            fila["dispositions"] = Nulo(l.Dispositions);

            foreach (var (columna, valor) in l.DatosLead)
            {
                fila[columna] = Nulo(valor);
            }
            fila["CAMPOS_EXTRA"] = Nulo(l.CamposExtraJson);
            tabla.Rows.Add(fila);
        }

        return tabla;
    }

    private static object Nulo(object? valor) => ProcedimientoCuenta.Nulo(valor);
}
