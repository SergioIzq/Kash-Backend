namespace Kash.Infrastructure.Persistence.Command.Entities;

/// <summary>
/// Ocurrencia de un programado (gasto, ingreso o traspaso) en una cuenta vinculada al banco. Solo existe cuando
/// tiene estado: las futuras se calculan al vuelo. Una por programado y fecha prevista (índice único), para que la
/// sincronización y Hangfire no registren dos veces la misma.
/// </summary>
public sealed class ProgramadoOcurrenciaRecord
{
    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    /// <summary>"gasto" · "ingreso" · "traspaso" (<see cref="Kash.Application.Features.Programados.TipoProgramado"/>).</summary>
    public string TipoProgramado { get; set; } = null!;
    public Guid ProgramadoId { get; set; }
    /// <summary>Día previsto (sin hora), según la frecuencia del programado.</summary>
    public DateTime FechaPrevista { get; set; }
    public DateTime VentanaDesde { get; set; }
    public DateTime VentanaHasta { get; set; }
    public string Estado { get; set; } = EstadoEsperada;
    /// <summary>Gasto, ingreso o traspaso de Kash que la cumple (o que se creó sin banco).</summary>
    public Guid? MovimientoKashId { get; set; }
    /// <summary>Movimiento del banco que la cumplió.</summary>
    public Guid? BancaMovimientoId { get; set; }
    public DateTime FechaActualizacion { get; set; }

    /// <summary>Se espera el movimiento del banco.</summary>
    public const string EstadoEsperada = "esperada";
    /// <summary>La cumplió un movimiento del banco (también antes de su fecha).</summary>
    public const string EstadoCumplida = "cumplida";
    /// <summary>Terminó la ventana sin movimiento del banco: solo se avisa.</summary>
    public const string EstadoVencida = "vencida";
    /// <summary>Se creó el movimiento como siempre porque la conexión no estaba sana.</summary>
    public const string EstadoCreada = "creada";
}
