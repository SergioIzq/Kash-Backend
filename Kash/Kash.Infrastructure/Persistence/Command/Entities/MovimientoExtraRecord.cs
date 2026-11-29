namespace Kash.Infrastructure.Persistence.Command.Entities;

public sealed class MovimientoExtraRecord
{
    public Guid MovimientoId { get; set; }
    public string Tipo { get; set; } = null!;
    public Guid UsuarioId { get; set; }
    public string? Etiquetas { get; set; }
    public string? AdjuntoUrl { get; set; }
    public Guid? PersonaId { get; set; }
    public decimal? ImportePersona { get; set; }
    public bool Liquidado { get; set; }
    public Guid? IngresoReembolsoId { get; set; }
    public DateTime FechaActualizacion { get; set; }
}
