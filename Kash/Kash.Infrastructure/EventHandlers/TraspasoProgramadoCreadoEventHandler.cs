using Kash.Application.Features.TraspasosProgramados.Commands.Execute;
using Kash.Domain.TraspasosProgramados.Eventos;
using Kash.Shared.Domain.ValueObjects;
using SergioIzq.Infrastructure.Kernel.Scheduling;
using Hangfire;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Kash.Infrastructure.EventHandlers;

/// <summary>
/// Programa en Hangfire el job recurrente de un traspaso programado al crearlo, y lo reprograma (o lo quita si
/// queda inactivo) al editarlo. El job se identifica por el Id del traspaso.
/// </summary>
public sealed class TraspasoProgramadoCreadoEventHandler
    : INotificationHandler<TraspasoProgramadoCreadoEvent>, INotificationHandler<TraspasoProgramadoReprogramadoEvent>
{
    private readonly IRecurringJobManager _recurringJobManager;
    private readonly ILogger<TraspasoProgramadoCreadoEventHandler> _logger;

    public TraspasoProgramadoCreadoEventHandler(
        IRecurringJobManager recurringJobManager,
        ILogger<TraspasoProgramadoCreadoEventHandler> logger)
    {
        _recurringJobManager = recurringJobManager;
        _logger = logger;
    }

    public Task Handle(TraspasoProgramadoCreadoEvent notification, CancellationToken cancellationToken)
    {
        Programar(notification.TraspasoProgramadoId, notification.Frecuencia, notification.FechaEjecucion);
        return Task.CompletedTask;
    }

    public Task Handle(TraspasoProgramadoReprogramadoEvent notification, CancellationToken cancellationToken)
    {
        if (notification.Activo)
            Programar(notification.TraspasoProgramadoId, notification.Frecuencia, notification.FechaEjecucion);
        else
            _recurringJobManager.RemoveIfExists(notification.TraspasoProgramadoId.ToString());
        return Task.CompletedTask;
    }

    private void Programar(Guid traspasoProgramadoId, Frecuencia frecuencia, DateTime fechaEjecucion)
    {
        try
        {
            var cronExpression = CronExpressionConverter.ConvertirFrecuenciaACron(frecuencia.Value, fechaEjecucion);
            var jobId = traspasoProgramadoId.ToString();

            _recurringJobManager.AddOrUpdate<IMediator>(
                jobId,
                mediator => mediator.Send(new ExecuteTraspasoProgramadoCommand(traspasoProgramadoId), CancellationToken.None),
                cronExpression,
                new RecurringJobOptions { TimeZone = TimeZoneInfo.Local });

            _logger.LogInformation("Job programado: {JobId} con expresión CRON: {CronExpression}", jobId, cronExpression);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al programar TraspasoProgramado {TraspasoProgramadoId}", traspasoProgramadoId);
        }
    }
}
