using Kash.Application.Interfaces;
using Kash.Application.Features.Ingresos.Commands;
using Kash.Application.Interfaces.Repositories;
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

namespace Kash.Application.Features.IngresosProgramados.Commands.Execute;

/// <summary>
/// Handler que ejecuta la lógica de negocio cuando Hangfire activa el job de un IngresoProgramado.
/// NUEVO: Envía email de notificación al usuario después de ejecutar.
/// </summary>
public sealed class ExecuteIngresoProgramadoCommandHandler : ICommandHandler<ExecuteIngresoProgramadoCommand>
{
    private readonly IIngresoProgramadoReadRepository _ingresoProgramadoReadRepository;
    private readonly IReadRepository<Usuario, UsuarioDto, UsuarioId> _usuarioReadRepository;
    private readonly IReadRepository<Cuenta, CuentaDto, CuentaId> _cuentaReadRepository;
    private readonly IMediator _mediator;
    private readonly IOcurrenciasProgramadoService _ocurrencias;
    private readonly IEmailService _emailService;
    private readonly IPushService _push;
    private readonly ILogger<ExecuteIngresoProgramadoCommandHandler> _logger;

    public ExecuteIngresoProgramadoCommandHandler(
        IIngresoProgramadoReadRepository ingresoProgramadoReadRepository,
        IReadRepository<Usuario, UsuarioDto, UsuarioId> usuarioReadRepository,
        IReadRepository<Cuenta, CuentaDto, CuentaId> cuentaReadRepository,
        IMediator mediator,
        IOcurrenciasProgramadoService ocurrencias,
        IEmailService emailService,
        IPushService push,
        ILogger<ExecuteIngresoProgramadoCommandHandler> logger)
    {
        _ingresoProgramadoReadRepository = ingresoProgramadoReadRepository;
        _usuarioReadRepository = usuarioReadRepository;
        _cuentaReadRepository = cuentaReadRepository;
        _mediator = mediator;
        _ocurrencias = ocurrencias;
        _emailService = emailService;
        _push = push;
        _logger = logger;
    }

    public async Task<Result> Handle(ExecuteIngresoProgramadoCommand request, CancellationToken cancellationToken)
    {
        var creado = false;
        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Ejecutando IngresoProgramado {IngresoProgramadoId}", request.hangfireId);
            }

            var ingresoProgramado = await _ingresoProgramadoReadRepository.GetByHangfireJobIdAsync(
                                    request.hangfireId.ToString(),
                                    cancellationToken);

            if (ingresoProgramado == null)
            {
                _logger.LogWarning("IngresoProgramado {IngresoProgramadoId} no encontrado", request.hangfireId);
                return Result.Failure(Error.NotFound($"IngresoProgramado con ID {request.hangfireId} no encontrado"));
            }

            // VALIDACIÓN: Si está inactivo, no ejecutar
            if (!ingresoProgramado.Activo)
            {
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("IngresoProgramado {IngresoProgramadoId} está inactivo, se omite la ejecución", request.hangfireId);
                }
                return Result.Success();
            }

            // Cuenta remunerada: el importe es el interés del periodo sobre el saldo actual de la cuenta.
            var importe = ingresoProgramado.Importe;
            if (ingresoProgramado.InteresAnual is { } interesAnual)
            {
                var cuenta = await _cuentaReadRepository.GetReadModelByIdAsync(ingresoProgramado.CuentaId, cancellationToken);
                importe = IngresoProgramado.CalcularInteres(cuenta?.Saldo ?? 0, interesAnual, ingresoProgramado.Frecuencia);
                if (importe <= 0)
                {
                    _logger.LogInformation("IngresoProgramado {IngresoProgramadoId}: saldo sin interés que abonar, se omite", request.hangfireId);
                    return Result.Success();
                }
            }

            // Cuenta vinculada al banco con conexión sana: no se crea, se espera el movimiento del banco.
            // ponytail: las cuentas remuneradas (interés calculado al ejecutar) siguen creándose siempre; su importe no se conoce antes.
            var ejecucion = ingresoProgramado.InteresAnual is null
                ? await _ocurrencias.DecidirEjecucionAsync(TipoProgramado.Ingreso, ingresoProgramado.Id, ingresoProgramado.UsuarioId,
                ingresoProgramado.Frecuencia, ingresoProgramado.FechaEjecucion, [ingresoProgramado.CuentaId], request.FechaPrevista, cancellationToken)
                : null;
            if (ejecucion is { Decision: not DecisionEjecucion.Crear })
            {
                _logger.LogInformation("IngresoProgramado {Id}: ocurrencia del {Fecha:yyyy-MM-dd} {Decision}, no se crea",
                    request.hangfireId, ejecucion.FechaPrevista, ejecucion.Decision);
                return Result.Success();
            }

            // 2. Crear el ingreso real
            var createIngresoCommand = new CreateIngresoCommand
            {
                Importe = importe,
                Fecha = DateTime.Now,
                ConceptoId = ingresoProgramado.ConceptoId,
                CategoriaId = ingresoProgramado.CategoriaId,
                ClienteId = ingresoProgramado.ClienteId,
                PersonaId = ingresoProgramado.PersonaId,
                CuentaId = ingresoProgramado.CuentaId,
                FormaPagoId = ingresoProgramado.FormaPagoId,
                UsuarioId = ingresoProgramado.UsuarioId,
                Descripcion = ingresoProgramado.Descripcion
            };

            var result = await _mediator.Send(createIngresoCommand, cancellationToken);

            if (result.IsSuccess)
            {
                creado = true;
                if (ejecucion is { CuentaVinculada: true })
                    await _ocurrencias.RegistrarCreadaAsync(TipoProgramado.Ingreso, ingresoProgramado.Id, ingresoProgramado.UsuarioId,
                        ingresoProgramado.Frecuencia, ejecucion!.FechaPrevista, result.Value, cancellationToken);
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Ingreso creado exitosamente desde IngresoProgramado {IngresoProgramadoId}", request.hangfireId);
                }

                // NUEVO: Enviar email de notificación al usuario
                await EnviarEmailNotificacionAsync(ingresoProgramado with { Importe = importe }, cancellationToken);

                // Aviso push (si el usuario lo tiene activado): sin importe, se ve en la pantalla de bloqueo.
                await _push.EnviarAsync(ingresoProgramado.UsuarioId, new NotificacionPush(
                    "Ingreso programado registrado",
                    string.IsNullOrWhiteSpace(ingresoProgramado.CuentaNombre) ? $"Se ha registrado «{ingresoProgramado.ConceptoNombre}»." : $"Se ha registrado «{ingresoProgramado.ConceptoNombre}» en {ingresoProgramado.CuentaNombre}.",
                    "/ingresos",
                    $"programado-{ingresoProgramado.Id:N}",
                    TipoAvisoPush.Programados), cancellationToken);
            }
            else
            {
                // Excepción (no Result.Failure) para que Hangfire reintente: no se creó nada, reintentar no duplica.
                throw new InvalidOperationException($"No se pudo crear el ingreso desde el IngresoProgramado {request.hangfireId}: {result.Error}");
            }

            return Result.Success();
        }
        catch (Exception ex) when (creado)
        {
            // El ingreso ya está guardado (falló el aviso): no se relanza, reintentar lo duplicaría.
            _logger.LogError(ex, "Ingreso creado desde IngresoProgramado {Id}, pero falló el aviso", request.hangfireId);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al ejecutar IngresoProgramado {Id}; Hangfire lo reintentará", request.hangfireId);
            throw;
        }
    }

    /// <summary>
    /// NUEVO: Envía un email al usuario notificando que se ejecutó el ingreso programado.
    /// </summary>
    private async Task EnviarEmailNotificacionAsync(IngresoProgramadoDto ingreso, CancellationToken cancellationToken)
    {
        try
        {
            // Obtener información del usuario
            var usuario = await _usuarioReadRepository.GetReadModelByIdAsync(ingreso.UsuarioId, cancellationToken);

            if (usuario == null)
            {
                _logger.LogWarning("No se pudo obtener el usuario {UsuarioId} para enviar email", ingreso.UsuarioId);
                return;
            }

            var emailBody = $@"
            <html>
                <body style='font-family: Arial, sans-serif; font-size: 16px; color: #333; line-height: 1.6;'>
                    <div style='max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #eee; border-radius: 8px;'>
                        
                        <h1 style='color: #4caf50; text-align: center;'>Ingreso Programado Ejecutado</h1>
                        
                        <p>Hola <strong>{usuario.Nombre}</strong>,</p>
                        
                        <p>Te informamos que se ha ejecutado exitosamente un ingreso programado en tu cuenta de <strong>Kash</strong>.</p>
                        
                        <div style='background-color: #e8f5e9; padding: 15px; border-radius: 4px; margin: 20px 0; border-left: 4px solid #4caf50;'>
                            <h3 style='margin-top: 0; color: #555;'>Detalles del Ingreso:</h3>
                            <ul style='list-style: none; padding: 0;'>
                                <li><strong>Importe:</strong> {ingreso.Importe:N2}€</li>
                                <li><strong>Fecha:</strong> {DateTime.Now:dd/MM/yyyy HH:mm}</li>
                                <li><strong>Frecuencia:</strong> {ingreso.Frecuencia}</li>
                                {(string.IsNullOrWhiteSpace(ingreso.Descripcion) ? "" : $"<li><strong>Descripción:</strong> {ingreso.Descripcion}</li>")}
                            </ul>
                        </div>
                        
                        <p style='font-size: 14px; color: #777;'>
                            Este es un mensaje automático. Si no esperabas este ingreso, por favor revisa la configuración de tus operaciones programadas en Kash.
                        </p>
                    </div>
                </body>
            </html>";

            var emailMessage = new EmailMessage(
                usuario.Correo,
                "Ingreso Programado Ejecutado - Kash",
                emailBody
            );

            _emailService.EnqueueEmail(emailMessage);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Email de notificación enviado a {Email} para IngresoProgramado {Id}", 
                    usuario.Correo, ingreso.Id);
            }
        }
        catch (Exception ex)
        {
            // No fallar la operación si el email falla
            _logger.LogError(ex, "Error al enviar email de notificación para IngresoProgramado {Id}", ingreso.Id);
        }
    }
}

