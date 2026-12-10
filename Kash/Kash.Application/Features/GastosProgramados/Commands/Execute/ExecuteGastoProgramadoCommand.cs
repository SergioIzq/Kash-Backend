using SergioIzq.Application.Kernel.Messaging;

namespace Kash.Application.Features.GastosProgramados.Commands.Execute;

/// <summary>
/// Comando que Hangfire ejecutará para crear un Gasto real desde un GastoProgramado.
/// Este comando es la unión entre la programación (Hangfire) y la lógica de negocio (CQRS).
/// </summary>
/// <param name="FechaPrevista">Ocurrencia concreta (la usa el vencimiento); null = la más cercana a hoy.</param>
public sealed record ExecuteGastoProgramadoCommand(Guid GastoProgramadoId, DateTime? FechaPrevista = null) : ICommand;
