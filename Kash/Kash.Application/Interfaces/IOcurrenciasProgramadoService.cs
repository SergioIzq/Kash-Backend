using Kash.Application.Features.Programados;

namespace Kash.Application.Interfaces;

/// <summary>Qué hace la ejecución de un programado en su fecha.</summary>
public enum DecisionEjecucion
{
    /// <summary>Crear el movimiento como siempre: la cuenta no tiene banco, o su conexión no está sana.</summary>
    Crear,
    /// <summary>No crear nada: la ocurrencia queda esperando el movimiento del banco.</summary>
    Esperar,
    /// <summary>No crear nada: el banco ya la cumplió (o ya se registró).</summary>
    Hecha
}

/// <param name="FechaPrevista">Día de la ocurrencia que se ejecuta.</param>
/// <param name="CuentaVinculada">Alguna de sus cuentas está vinculada al banco: al crear, se registra la ocurrencia.</param>
public sealed record EjecucionProgramado(DecisionEjecucion Decision, DateTime FechaPrevista, bool CuentaVinculada);

/// <summary>
/// Ocurrencias de los programados en cuentas vinculadas al banco: deciden si el programado crea el movimiento o lo
/// espera del banco, vencen las que no llegan y avisan al usuario.
/// </summary>
public interface IOcurrenciasProgramadoService
{
    /// <summary>
    /// Decide la ocurrencia de <paramref name="fechaPrevista"/> (si es null, la más cercana a hoy) según el estado de las
    /// <paramref name="cuentas"/> ahora mismo. Con <see cref="DecisionEjecucion.Esperar"/> ya queda registrada como esperada.
    /// </summary>
    Task<EjecucionProgramado> DecidirEjecucionAsync(
        string tipo, Guid programadoId, Guid usuarioId, string frecuencia, DateTime fechaEjecucion,
        IReadOnlyList<Guid> cuentas, DateTime? fechaPrevista, CancellationToken ct = default);

    /// <summary>Anota que la ocurrencia se creó sin banco, para que no se espere ni se vuelva a crear.</summary>
    Task RegistrarCreadaAsync(string tipo, Guid programadoId, Guid usuarioId, string frecuencia, DateTime fechaPrevista,
        Guid? movimientoKashId, CancellationToken ct = default);

    /// <summary>Programados activos con alguna cuenta vinculada al banco: los que pueden cumplirse con un movimiento suyo.</summary>
    Task<List<ProgramadoEsperable>> ProgramadosEsperablesAsync(Guid usuarioId, CancellationToken ct = default);

    /// <summary>
    /// Qué ocurrencias del rango puede cumplir un movimiento del banco: las esperadas y las de hoy en adelante aún sin
    /// registrar. Las pasadas sin registro ya las creó el programado (las absorbe el emparejado).
    /// </summary>
    Task<Func<ProgramadoEsperable, DateTime, bool>> DisponibilidadAsync(Guid usuarioId, CancellationToken ct = default);

    /// <summary>Aviso «recibo recibido» (email y push) al cumplirse una ocurrencia con el movimiento del banco.</summary>
    Task AvisarRecibidoAsync(Guid usuarioId, ProgramadoEsperable programado, decimal importe, DateTime fecha, CancellationToken ct = default);

    /// <summary>
    /// Job diario: las esperadas cuya ventana terminó pasan a vencidas (y se avisa) si el banco ya leyó después del
    /// final de la ventana; si la conexión ya no está sana, el programado crea el movimiento como siempre.
    /// </summary>
    Task ProcesarVencidasAsync(CancellationToken ct = default);
}
