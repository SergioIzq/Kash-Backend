using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Application.Features.TraspasosProgramados.Commands;

public sealed record UpdateTraspasoProgramadoCommand : AbsUpdateCommand<TraspasoProgramado, TraspasoProgramadoId, TraspasoProgramadoDto>
{
    public required Guid CuentaOrigenId { get; init; }
    public required Guid CuentaDestinoId { get; init; }
    public required decimal Importe { get; init; }
    /// <summary>En una cuenta vinculada al banco, el cargo real puede variar hasta <see cref="MargenImporte"/> %.</summary>
    public bool ImporteVariable { get; init; }
    public decimal? MargenImporte { get; init; }
    public required DateTime FechaEjecucion { get; init; }
    public required string Frecuencia { get; init; }
    public required Guid UsuarioId { get; init; }
    public required string HangfireJobId { get; init; }
    public string? Descripcion { get; init; }
    public bool Activo { get; init; }
}
