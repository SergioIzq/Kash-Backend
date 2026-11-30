using Kash.Application.Features.Papelera;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SergioIzq.Application.Kernel.Services;

namespace Kash.Infrastructure.Services;

/// <summary>Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor).</summary>
public sealed class PapeleraService : IPapeleraService
{
    // Mismo contenedor que usa SubirTicketCommandHandler.
    private const string ContenedorTickets = "tickets";

    private readonly KashDbContext _context;
    private readonly IFileStorageService _fileStorage;
    private readonly ILogger<PapeleraService> _logger;

    public PapeleraService(
        KashDbContext context,
        IFileStorageService fileStorage,
        IConfiguration configuration,
        ILogger<PapeleraService> logger)
    {
        _context = context;
        _fileStorage = fileStorage;
        _logger = logger;
        VentanaRestauracion = configuration.GetValue<TimeSpan?>("Kash:Papelera:VentanaRestauracion") ?? TimeSpan.FromDays(30);
    }

    public TimeSpan VentanaRestauracion { get; }

    public async Task<IMovimientoEliminable?> GetEliminadoAsync(TipoMovimiento tipo, Guid id, Guid usuarioId, CancellationToken cancellationToken = default)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);

        // IgnoreQueryFilters salta el filtro de borrado lógico: el usuario se filtra siempre aquí.
        switch (tipo)
        {
            case TipoMovimiento.Gasto:
                var gastoId = GastoId.CreateFromDatabase(id);
                return await _context.Set<Gasto>().IgnoreQueryFilters().AsTracking()
                    .FirstOrDefaultAsync(g => g.Id == gastoId && g.UsuarioId == usuario && g.DeletedAt != null, cancellationToken);
            case TipoMovimiento.Ingreso:
                var ingresoId = IngresoId.CreateFromDatabase(id);
                return await _context.Set<Ingreso>().IgnoreQueryFilters().AsTracking()
                    .FirstOrDefaultAsync(i => i.Id == ingresoId && i.UsuarioId == usuario && i.DeletedAt != null, cancellationToken);
            case TipoMovimiento.Traspaso:
                var traspasoId = TraspasoId.CreateFromDatabase(id);
                return await _context.Set<Traspaso>().IgnoreQueryFilters().AsTracking()
                    .FirstOrDefaultAsync(t => t.Id == traspasoId && t.UsuarioId == usuario && t.DeletedAt != null, cancellationToken);
            default:
                return null;
        }
    }

    public async Task<int> PurgarAsync(CancellationToken cancellationToken = default)
    {
        // Lo que ya no se puede restaurar (el handler devuelve 409 con este mismo límite).
        var limite = DateTime.UtcNow - VentanaRestauracion;

        var gastos = _context.Set<Gasto>().IgnoreQueryFilters().Where(g => g.DeletedAt < limite);
        var ingresos = _context.Set<Ingreso>().IgnoreQueryFilters().Where(i => i.DeletedAt < limite);
        var traspasos = _context.Set<Traspaso>().IgnoreQueryFilters().Where(t => t.DeletedAt < limite);

        var gastoIds = (await gastos.Select(g => g.Id).ToListAsync(cancellationToken)).Select(id => id.Value).ToList();
        var ingresoIds = (await ingresos.Select(i => i.Id).ToListAsync(cancellationToken)).Select(id => id.Value).ToList();

        // Etiquetas, ticket y parte compartida viven en movimientos_extra (solo gastos e ingresos).
        var extras = _context.MovimientosExtra.Where(e =>
            (e.Tipo == "gasto" && gastoIds.Contains(e.MovimientoId)) ||
            (e.Tipo == "ingreso" && ingresoIds.Contains(e.MovimientoId)));
        var adjuntos = await extras.Where(e => e.AdjuntoUrl != null).Select(e => e.AdjuntoUrl!).ToListAsync(cancellationToken);

        var purgados = await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            await extras.ExecuteDeleteAsync(cancellationToken);
            var total = await gastos.ExecuteDeleteAsync(cancellationToken)
                + await ingresos.ExecuteDeleteAsync(cancellationToken)
                + await traspasos.ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return total;
        });

        // Ficheros después del commit: si alguno falla queda huérfano, pero no se pierde ningún dato.
        foreach (var adjunto in adjuntos)
        {
            try
            {
                await _fileStorage.DeleteFileAsync(adjunto, ContenedorTickets);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo borrar el ticket {Adjunto} al purgar la papelera", adjunto);
            }
        }

        _logger.LogInformation("Papelera purgada: {Total} movimientos eliminados antes de {Limite:u}", purgados, limite);
        return purgados;
    }
}
