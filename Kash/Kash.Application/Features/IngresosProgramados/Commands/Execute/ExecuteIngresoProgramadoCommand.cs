using SergioIzq.Application.Kernel.Messaging;

namespace Kash.Application.Features.IngresosProgramados.Commands.Execute;

/// <summary>
/// Comando que Hangfire ejecutará para crear un Ingreso real desde un IngresoProgramado.
/// Este comando es la unión entre la programación (Hangfire) y la lógica de negocio (CQRS).
/// </summary>
/// <param name="FechaPrevista">Ocurrencia concreta (la usa el vencimiento); null = la más cercana a hoy.</param>
public sealed record ExecuteIngresoProgramadoCommand(Guid hangfireId, DateTime? FechaPrevista = null) : ICommand;
