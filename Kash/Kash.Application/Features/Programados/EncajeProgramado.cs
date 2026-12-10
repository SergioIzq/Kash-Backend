using Kash.Application.Features.Banca;
using Kash.Application.Features.Dashboard.Queries;

namespace Kash.Application.Features.Programados;

/// <summary>Tipo de programado de una ocurrencia.</summary>
public static class TipoProgramado
{
    public const string Gasto = "gasto";
    public const string Ingreso = "ingreso";
    public const string Traspaso = "traspaso";
}

/// <summary>
/// Programado de una cuenta vinculada al banco cuyas ocurrencias se esperan del banco. <see cref="CuentaSalida"/> es
/// la cuenta de un gasto o el origen de un traspaso; <see cref="CuentaEntrada"/>, la de un ingreso o el destino.
/// </summary>
public sealed record ProgramadoEsperable(
    string Tipo,
    Guid Id,
    string Nombre,
    decimal Importe,
    bool ImporteVariable,
    decimal? MargenImporte,
    string? Huella,
    string Frecuencia,
    DateTime FechaEjecucion,
    Guid? CuentaSalida,
    Guid? CuentaEntrada);

/// <summary>Movimiento leído del banco, en la cuenta de Kash a la que está vinculada su cuenta bancaria.</summary>
public sealed record MovimientoBancoEncaje(Guid CuentaKashId, bool EsGasto, DateTime Fecha, decimal Importe, string Descripcion);

/// <summary>Una ocurrencia concreta de un programado que podría ser el movimiento del banco.</summary>
public sealed record OcurrenciaCandidata(ProgramadoEsperable Programado, DateTime FechaPrevista);

public enum NivelEncaje { SinCandidatas, Seguro, Dudoso }

/// <summary>
/// Resultado de comparar un movimiento del banco con las ocurrencias esperadas. En <see cref="NivelEncaje.Seguro"/>,
/// <see cref="Candidatas"/> tiene una sola, la que se cumple; <see cref="Huella"/> es la contraparte del movimiento.
/// </summary>
public sealed record ResultadoEncaje(NivelEncaje Nivel, IReadOnlyList<OcurrenciaCandidata> Candidatas, string? Huella);

/// <summary>
/// Reglas para decidir si un movimiento del banco es la ocurrencia de un programado. Sin estado: las usan la
/// sincronización, la bandeja y la ejecución de los programados.
/// </summary>
public static class EncajeProgramado
{
    /// <summary>Días antes y después de la fecha prevista en los que el banco puede cumplir la ocurrencia.</summary>
    // ponytail: valores fijos por frecuencia; si los datos reales piden otros, ajustarlos aquí (o por programado).
    public static (int Antes, int Despues) DiasVentana(string frecuencia) =>
        (frecuencia ?? string.Empty).ToUpperInvariant() switch
        {
            "DIARIO" => (0, 0),
            "SEMANAL" => (2, 3),
            _ => (5, 7)
        };

    public static (DateTime Desde, DateTime Hasta) Ventana(string frecuencia, DateTime fechaPrevista)
    {
        var (antes, despues) = DiasVentana(frecuencia);
        return (fechaPrevista.Date.AddDays(-antes), fechaPrevista.Date.AddDays(despues));
    }

    /// <summary>Contraparte del movimiento (o, si no hay, el patrón de su descripción) en mayúsculas.</summary>
    public static string? Huella(string? descripcion) =>
        (PatronBanco.Contraparte(descripcion) ?? PatronBanco.Sugerido(descripcion))?.Trim().ToUpperInvariant() is { Length: > 0 } h ? h : null;

    /// <summary>El importe del banco encaja: exacto o, con importe variable, dentro del margen.</summary>
    public static bool ImporteEncaja(ProgramadoEsperable p, decimal importeBanco) =>
        p.ImporteVariable && p.MargenImporte is { } margen
            ? Math.Abs(importeBanco - p.Importe) <= p.Importe * margen / 100m
            : importeBanco == p.Importe;

    /// <summary>
    /// Ocurrencias de los programados que podrían ser el movimiento: misma cuenta y sentido, el movimiento dentro de
    /// su ventana y, además, importe que encaja o huella que coincide (si no, ni se sugiere). Solo cuentan las que
    /// <paramref name="disponible"/> deja: esperadas, o futuras aún sin registrar.
    /// </summary>
    public static List<OcurrenciaCandidata> Candidatas(
        MovimientoBancoEncaje mov, IEnumerable<ProgramadoEsperable> programados, Func<ProgramadoEsperable, DateTime, bool> disponible)
    {
        var huella = Huella(mov.Descripcion);
        var fecha = mov.Fecha.Date;
        var candidatas = new List<OcurrenciaCandidata>();
        foreach (var p in programados)
        {
            if ((mov.EsGasto ? p.CuentaSalida : p.CuentaEntrada) != mov.CuentaKashId) continue;
            if (!ImporteEncaja(p, mov.Importe) && !(p.Huella is not null && p.Huella == huella)) continue;

            var (antes, despues) = DiasVentana(p.Frecuencia);
            // Ocurrencias cuya ventana contiene la fecha del movimiento: previstas entre fecha − después y fecha + antes.
            var ocurrencia = OcurrenciasProgramado.EnRango(p.FechaEjecucion.Date, p.Frecuencia, fecha.AddDays(-despues - 1), fecha.AddDays(antes))
                .Select(d => d.Date)
                .Where(d => disponible(p, d))
                .OrderBy(d => Math.Abs((d - fecha).TotalDays))
                .Cast<DateTime?>()
                .FirstOrDefault();
            if (ocurrencia is { } d) candidatas.Add(new OcurrenciaCandidata(p, d));
        }
        return candidatas;
    }

    /// <summary>
    /// Seguro: una sola candidata con la huella del movimiento y el importe en margen; o, si ninguna la tiene, una
    /// sola candidata sin huella con el importe exacto. Cualquier otra cosa con candidatas es dudosa.
    /// </summary>
    public static ResultadoEncaje Clasificar(MovimientoBancoEncaje mov, IReadOnlyList<OcurrenciaCandidata> candidatas)
    {
        var huella = Huella(mov.Descripcion);
        if (candidatas.Count == 0) return new ResultadoEncaje(NivelEncaje.SinCandidatas, [], huella);

        var conHuella = candidatas
            .Where(c => huella is not null && c.Programado.Huella == huella && ImporteEncaja(c.Programado, mov.Importe)).ToList();
        if (conHuella.Count == 1) return new ResultadoEncaje(NivelEncaje.Seguro, conHuella, huella);

        if (conHuella.Count == 0)
        {
            var exactas = candidatas.Where(c => c.Programado.Huella is null && c.Programado.Importe == mov.Importe).ToList();
            if (exactas.Count == 1) return new ResultadoEncaje(NivelEncaje.Seguro, exactas, huella);
        }

        var ordenadas = candidatas
            .OrderByDescending(c => c.Programado.Huella is not null && c.Programado.Huella == huella)
            .ThenBy(c => Math.Abs(c.Programado.Importe - mov.Importe))
            .ThenBy(c => Math.Abs((c.FechaPrevista - mov.Fecha.Date).TotalDays))
            .ToList();
        return new ResultadoEncaje(NivelEncaje.Dudoso, ordenadas, huella);
    }
}
