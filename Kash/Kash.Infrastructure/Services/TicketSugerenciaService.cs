using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Application.Dtos;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Completa un ticket leído con concepto, categoría, forma de pago y cuenta. No hay reglas que mantener:
/// aprende del historial, así que el segundo ticket de un proveedor nuevo ya sale completo.
/// Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor).
/// </summary>
public sealed class TicketSugerenciaService : ITicketSugerencias
{
    private const int HistorialProveedor = 10;
    private const int HistorialFormaPago = 20;

    // Palabras que delatan el tipo de pago en el ticket, y las que lo identifican en el nombre de la forma de pago del usuario.
    private static readonly (string[] EnTicket, string[] EnNombre)[] TiposPago =
    [
        (["EFECTIVO", "METALICO", "CONTADO"], ["EFECTIVO", "METALICO", "CONTADO", "CASH"]),
        (["TARJETA", "VISA", "MASTERCARD", "MAESTRO", "CONTACTLESS", "DEBITO", "CREDITO", "AMEX"], ["TARJETA", "VISA", "MASTERCARD", "CREDITO", "DEBITO", "AMEX"]),
        (["BIZUM"], ["BIZUM"]),
    ];

    private readonly KashDbContext _context;

    public TicketSugerenciaService(KashDbContext context) => _context = context;

    public async Task<TicketLeido> CompletarAsync(Guid usuarioId, TicketLeido ticket, string? texto, CancellationToken cancellationToken = default)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var historial = await HistorialProveedorAsync(usuario, ticket.ProveedorId, cancellationToken);

        var formaDelTicket = await FormaPagoDelTextoAsync(usuario, texto, historial, cancellationToken);
        var formaPago = formaDelTicket ?? Moda(historial.Select(h => h.FormaPago));

        // La cuenta sigue a la forma de pago: si el ticket dice efectivo, no sugerir la cuenta del banco.
        Guid? cuenta = null;
        if (formaPago is { } fp)
        {
            cuenta = Moda(historial.Where(h => h.FormaPago == fp).Select(h => h.Cuenta))
                ?? Moda(await CuentasConFormaPagoAsync(usuario, fp, cancellationToken));
        }
        if (cuenta is null && formaDelTicket is null)
            cuenta = Moda(historial.Select(h => h.Cuenta));

        var concepto = Moda(historial.Select(h => h.Concepto));

        return await ConNombresAsync(ticket with
        {
            ConceptoId = concepto,
            FormaPagoId = formaPago,
            FormaPagoDelTicket = formaDelTicket is not null,
            CuentaId = cuenta
        }, cancellationToken);
    }

    private async Task<List<(Guid Concepto, Guid Cuenta, Guid FormaPago)>> HistorialProveedorAsync(
        UsuarioId usuario, Guid? proveedorId, CancellationToken cancellationToken)
    {
        if (proveedorId is null) return [];

        ProveedorId? proveedor = ProveedorId.CreateFromDatabase(proveedorId.Value);
        var filas = await _context.Set<Gasto>().AsNoTracking()
            .Where(g => g.UsuarioId == usuario && g.ProveedorId == proveedor)
            .OrderByDescending(g => g.Fecha).ThenByDescending(g => g.FechaCreacion)
            .Take(HistorialProveedor)
            .Select(g => new { g.ConceptoId, g.CuentaId, g.FormaPagoId })
            .ToListAsync(cancellationToken);
        return filas.Select(f => (f.ConceptoId.Value, f.CuentaId.Value, f.FormaPagoId.Value)).ToList();
    }

    private async Task<List<Guid>> CuentasConFormaPagoAsync(UsuarioId usuario, Guid formaPagoId, CancellationToken cancellationToken)
    {
        var formaPago = FormaPagoId.CreateFromDatabase(formaPagoId);
        var cuentas = await _context.Set<Gasto>().AsNoTracking()
            .Where(g => g.UsuarioId == usuario && g.FormaPagoId == formaPago)
            .OrderByDescending(g => g.Fecha).ThenByDescending(g => g.FechaCreacion)
            .Take(HistorialFormaPago)
            .Select(g => g.CuentaId)
            .ToListAsync(cancellationToken);
        return cuentas.Select(c => c.Value).ToList();
    }

    /// <summary>Forma de pago del usuario que corresponde al texto del ticket; null si no lo dice o es ambiguo.</summary>
    private async Task<Guid?> FormaPagoDelTextoAsync(
        UsuarioId usuario, string? texto, List<(Guid Concepto, Guid Cuenta, Guid FormaPago)> historial, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;

        var palabras = ProveedorCoincidenciaService.Normalizar(texto).Split(' ').ToHashSet();
        var tipos = TiposPago.Where(t => t.EnTicket.Any(palabras.Contains)).ToList();
        if (tipos.Count != 1) return null; // nada, o "TARJETA" y "EFECTIVO" a la vez

        var formas = await _context.Set<FormaPago>().AsNoTracking()
            .Where(f => f.UsuarioId == usuario)
            .Select(f => new { f.Id, f.Nombre })
            .ToListAsync(cancellationToken);
        var candidatas = formas
            .Where(f => ProveedorCoincidenciaService.Normalizar(f.Nombre.Value).Split(' ').Any(tipos[0].EnNombre.Contains))
            .Select(f => f.Id.Value)
            .ToList();

        // Varias tarjetas: la que suele usar con este proveedor, si la hay.
        return candidatas.Count == 1
            ? candidatas[0]
            : Moda(historial.Select(h => h.FormaPago).Where(candidatas.Contains));
    }

    private async Task<TicketLeido> ConNombresAsync(TicketLeido ticket, CancellationToken cancellationToken)
    {
        if (ticket.ConceptoId is { } c)
        {
            var conceptoId = ConceptoId.CreateFromDatabase(c);
            var concepto = await _context.Set<Concepto>().AsNoTracking()
                .Where(x => x.Id == conceptoId)
                .Select(x => new { x.Nombre, x.CategoriaId })
                .FirstOrDefaultAsync(cancellationToken);
            if (concepto is not null)
            {
                var categoriaId = concepto.CategoriaId;
                var categoria = await _context.Set<Categoria>().AsNoTracking()
                    .Where(x => x.Id == categoriaId)
                    .Select(x => new { x.Nombre })
                    .FirstOrDefaultAsync(cancellationToken);
                ticket = ticket with
                {
                    ConceptoNombre = concepto.Nombre.Value,
                    CategoriaId = categoriaId.Value,
                    CategoriaNombre = categoria?.Nombre.Value
                };
            }
        }

        if (ticket.FormaPagoId is { } f)
        {
            var formaPagoId = FormaPagoId.CreateFromDatabase(f);
            var forma = await _context.Set<FormaPago>().AsNoTracking()
                .Where(x => x.Id == formaPagoId).Select(x => new { x.Nombre }).FirstOrDefaultAsync(cancellationToken);
            ticket = ticket with { FormaPagoNombre = forma?.Nombre.Value };
        }

        if (ticket.CuentaId is { } cu)
        {
            var cuentaId = CuentaId.CreateFromDatabase(cu);
            var cuenta = await _context.Set<Cuenta>().AsNoTracking()
                .Where(x => x.Id == cuentaId).Select(x => new { x.Nombre }).FirstOrDefaultAsync(cancellationToken);
            ticket = ticket with { CuentaNombre = cuenta?.Nombre.Value };
        }

        return ticket;
    }

    /// <summary>El valor más repetido; en empate, el más reciente (la lista viene ordenada de nuevo a viejo).</summary>
    private static Guid? Moda(IEnumerable<Guid> valores)
        => valores.GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => (Guid?)g.Key).FirstOrDefault();
}
