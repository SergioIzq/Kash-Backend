using Kash.Application.Features.Traspasos.Commands;
using Kash.Application.Interfaces;
using Kash.Application.Features.Programados;
using Kash.Domain;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Application.Kernel.Services;
using Kash.Shared.Application.Dtos;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces.Repositories;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Kash.Application.Features.TraspasosProgramados.Commands.Execute;

/// <summary>
/// Handler que ejecuta la lógica de negocio cuando Hangfire activa el job de un TraspasoProgramado.
/// NUEVO: Envía email de notificación al usuario después de ejecutar.
/// </summary>
public sealed class ExecuteTraspasoProgramadoCommandHandler : ICommandHandler<ExecuteTraspasoProgramadoCommand>
{
    private readonly IReadRepository<TraspasoProgramado, TraspasoProgramadoDto, TraspasoProgramadoId> _traspasoProgramadoReadRepository;
    private readonly IReadRepository<Usuario, UsuarioDto, UsuarioId> _usuarioReadRepository;
    private readonly IMediator _mediator;
    private readonly IOcurrenciasProgramadoService _ocurrencias;
    private readonly IEmailService _emailService;
    private readonly ILogger<ExecuteTraspasoProgramadoCommandHandler> _logger;

    public ExecuteTraspasoProgramadoCommandHandler(
        IReadRepository<TraspasoProgramado, TraspasoProgramadoDto, TraspasoProgramadoId> traspasoProgramadoReadRepository,
        IReadRepository<Usuario, UsuarioDto, UsuarioId> usuarioReadRepository,
        IMediator mediator,
        IOcurrenciasProgramadoService ocurrencias,
        IEmailService emailService,
        ILogger<ExecuteTraspasoProgramadoCommandHandler> logger)
    {
        _traspasoProgramadoReadRepository = traspasoProgramadoReadRepository;
        _usuarioReadRepository = usuarioReadRepository;
        _mediator = mediator;
        _ocurrencias = ocurrencias;
        _emailService = emailService;
        _logger = logger;
    }

    public async Task<Result> Handle(ExecuteTraspasoProgramadoCommand request, CancellationToken cancellationToken)
    {
        var creado = false;
        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Ejecutando TraspasoProgramado {TraspasoProgramadoId}", request.TraspasoProgramadoId);
            }

            // 1. Obtener el TraspasoProgramado
            var traspasoProgramado = await _traspasoProgramadoReadRepository.GetReadModelByIdAsync(
                request.TraspasoProgramadoId,
                cancellationToken);

            if (traspasoProgramado == null)
            {
                _logger.LogWarning("TraspasoProgramado {TraspasoProgramadoId} no encontrado", request.TraspasoProgramadoId);
                return Result.Failure(Error.NotFound($"TraspasoProgramado con ID {request.TraspasoProgramadoId} no encontrado"));
            }

            // VALIDACIÓN: Si está inactivo, no ejecutar
            if (!traspasoProgramado.Activo)
            {
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("TraspasoProgramado {TraspasoProgramadoId} está inactivo, se omite la ejecución", request.TraspasoProgramadoId);
                }
                return Result.Success();
            }

            // Cuenta vinculada al banco con conexión sana: no se crea, se espera el movimiento del banco.
            var ejecucion = await _ocurrencias.DecidirEjecucionAsync(TipoProgramado.Traspaso, traspasoProgramado.Id, traspasoProgramado.UsuarioId,
                traspasoProgramado.Frecuencia, traspasoProgramado.FechaEjecucion, [traspasoProgramado.CuentaOrigenId, traspasoProgramado.CuentaDestinoId], request.FechaPrevista, cancellationToken);
            if (ejecucion.Decision != DecisionEjecucion.Crear)
            {
                _logger.LogInformation("TraspasoProgramado {Id}: ocurrencia del {Fecha:yyyy-MM-dd} {Decision}, no se crea",
                    request.TraspasoProgramadoId, ejecucion.FechaPrevista, ejecucion.Decision);
                return Result.Success();
            }

            // 2. Crear el traspaso real
            var createTraspasoCommand = new CreateTraspasoCommand
            {
                Importe = traspasoProgramado.Importe,
                Fecha = DateTime.Now,
                CuentaDestinoId = traspasoProgramado.CuentaDestinoId,
                CuentaOrigenId = traspasoProgramado.CuentaOrigenId,
                UsuarioId = traspasoProgramado.UsuarioId,
                Descripcion = traspasoProgramado.Descripcion
            };

            var result = await _mediator.Send(createTraspasoCommand, cancellationToken);

            if (result.IsSuccess)
            {
                creado = true;
                if (ejecucion.CuentaVinculada)
                    await _ocurrencias.RegistrarCreadaAsync(TipoProgramado.Traspaso, traspasoProgramado.Id, traspasoProgramado.UsuarioId,
                        traspasoProgramado.Frecuencia, ejecucion!.FechaPrevista, result.Value, cancellationToken);
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Traspaso creado exitosamente desde TraspasoProgramado {TraspasoProgramadoId}", request.TraspasoProgramadoId);
                }

                // NUEVO: Enviar email de notificación al usuario
                await EnviarEmailNotificacionAsync(traspasoProgramado, cancellationToken);
            }
            else
            {
                // Excepción (no Result.Failure) para que Hangfire reintente: no se creó nada, reintentar no duplica.
                throw new InvalidOperationException($"No se pudo crear el traspaso desde el TraspasoProgramado {request.TraspasoProgramadoId}: {result.Error}");
            }

            return Result.Success();
        }
        catch (Exception ex) when (creado)
        {
            // El traspaso ya está guardado (falló el aviso): no se relanza, reintentar lo duplicaría.
            _logger.LogError(ex, "Traspaso creado desde TraspasoProgramado {Id}, pero falló el aviso", request.TraspasoProgramadoId);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al ejecutar TraspasoProgramado {Id}; Hangfire lo reintentará", request.TraspasoProgramadoId);
            throw;
        }
    }

    /// <summary>
    /// NUEVO: Envía un email al usuario notificando que se ejecutó el traspaso programado.
    /// </summary>
    private async Task EnviarEmailNotificacionAsync(TraspasoProgramadoDto traspaso, CancellationToken cancellationToken)
    {
        try
        {
            // Obtener información del usuario
            var usuario = await _usuarioReadRepository.GetReadModelByIdAsync(traspaso.UsuarioId, cancellationToken);

            if (usuario == null)
            {
                _logger.LogWarning("No se pudo obtener el usuario {UsuarioId} para enviar email", traspaso.UsuarioId);
                return;
            }

            var emailBody = $@"
            <html>
                <body style='font-family: Arial, sans-serif; font-size: 16px; color: #333; line-height: 1.6;'>
                    <div style='max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #eee; border-radius: 8px;'>
                        
                        <h1 style='color: #2196F3; text-align: center;'>Traspaso Programado Ejecutado</h1>
                        
                        <p>Hola <strong>{usuario.Nombre}</strong>,</p>
                        
                        <p>Te informamos que se ha ejecutado exitosamente un traspaso programado en tu cuenta de <strong>Kash</strong>.</p>
                        
                        <div style='background-color: #f5f5f5; padding: 15px; border-radius: 4px; margin: 20px 0;'>
                            <h3 style='margin-top: 0; color: #555;'>Detalles del Traspaso:</h3>
                            <ul style='list-style: none; padding: 0;'>
                                <li><strong>Importe:</strong> {traspaso.Importe:N2}€</li>
                                <li><strong>Fecha:</strong> {DateTime.Now:dd/MM/yyyy HH:mm}</li>
                                <li><strong>Frecuencia:</strong> {traspaso.Frecuencia}</li>
                                {(string.IsNullOrWhiteSpace(traspaso.Descripcion) ? "" : $"<li><strong>Descripción:</strong> {traspaso.Descripcion}</li>")}
                            </ul>
                        </div>
                        
                        <p style='font-size: 14px; color: #777;'>
                            Este es un mensaje automático. Si no esperabas este traspaso, por favor revisa la configuración de tus operaciones programadas en Kash.
                        </p>
                    </div>
                </body>
            </html>";

            var emailMessage = new EmailMessage(
                usuario.Correo,
                "Traspaso Programado Ejecutado - Kash",
                emailBody
            );

            _emailService.EnqueueEmail(emailMessage);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Email de notificación enviado a {Email} para TraspasoProgramado {Id}", 
                    usuario.Correo, traspaso.Id);
            }
        }
        catch (Exception ex)
        {
            // No fallar la operación si el email falla
            _logger.LogError(ex, "Error al enviar email de notificación para TraspasoProgramado {Id}", traspaso.Id);
        }
    }
}

