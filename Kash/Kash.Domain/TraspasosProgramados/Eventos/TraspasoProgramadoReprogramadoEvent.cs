using SergioIzq.Domain.Kernel.Events;
using Kash.Shared.Domain.ValueObjects;

namespace Kash.Domain.TraspasosProgramados.Eventos;

/// <summary>
/// Se dispara en cada edición: la infraestructura vuelve a programar el job (fecha/frecuencia) o lo quita si queda inactivo.
/// </summary>
public sealed record TraspasoProgramadoReprogramadoEvent(
    Guid TraspasoProgramadoId,
    Frecuencia Frecuencia,
    DateTime FechaEjecucion,
    bool Activo
) : DomainEventBase;
