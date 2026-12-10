using Kash.Application.Features.Dashboard.Queries;
using Kash.Application.Features.GastosProgramados.Commands.Execute;
using Kash.Application.Features.IngresosProgramados.Commands.Execute;
using Kash.Application.Features.Programados;
using Kash.Application.Features.TraspasosProgramados.Commands.Execute;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SergioIzq.Application.Kernel.Services;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Ocurrencias de los programados en cuentas vinculadas al banco (ver <see cref="IOcurrenciasProgramadoService"/>).
/// Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor). En los logs solo van ids y recuentos.
/// </summary>
public sealed class OcurrenciasProgramadoService : IOcurrenciasProgramadoService
{
    /// <summary>Hasta dónde se busca la ocurrencia más cercana a hoy cuando no se indica (cubre reintentos de Hangfire).</summary>
    private const int DiasBusquedaOcurrencia = 8;

    private readonly KashDbContext _db;
    private readonly ISender _sender;
    private readonly IPushService _push;
    private readonly IEmailService _email;
    private readonly ILogger<OcurrenciasProgramadoService> _logger;

    public OcurrenciasProgramadoService(KashDbContext db, ISender sender, IPushService push, IEmailService email,
        ILogger<OcurrenciasProgramadoService> logger)
    {
        _db = db;
        _sender = sender;
        _push = push;
        _email = email;
        _logger = logger;
    }

    // ---------------------------------------------------------------- Ejecución

    public async Task<EjecucionProgramado> DecidirEjecucionAsync(
        string tipo, Guid programadoId, Guid usuarioId, string frecuencia, DateTime fechaEjecucion,
        IReadOnlyList<Guid> cuentas, DateTime? fechaPrevista, CancellationToken ct = default)
    {
        var hoy = DateTime.Today;
        var fecha = (fechaPrevista ?? OcurrenciasProgramado
            .EnRango(fechaEjecucion.Date, frecuencia, hoy.AddDays(-DiasBusquedaOcurrencia), hoy.AddDays(DiasBusquedaOcurrencia))
            .OrderBy(d => Math.Abs((d.Date - hoy).TotalDays))
            .Cast<DateTime?>().FirstOrDefault() ?? hoy).Date;

        var fila = await FilaAsync(tipo, programadoId, fecha, ct);
        if (fila is { Estado: ProgramadoOcurrenciaRecord.EstadoCumplida or ProgramadoOcurrenciaRecord.EstadoCreada })
            return new EjecucionProgramado(DecisionEjecucion.Hecha, fecha, true);

        var estado = await EstadoCuentasAsync(cuentas, ct);
        if (estado.Count == 0) return new EjecucionProgramado(DecisionEjecucion.Crear, fecha, false);
        if (!estado.Values.Any(e => e.Sana)) return new EjecucionProgramado(DecisionEjecucion.Crear, fecha, true);
        if (fila is not null) return new EjecucionProgramado(DecisionEjecucion.Esperar, fecha, true);

        var (desde, hasta) = EncajeProgramado.Ventana(frecuencia, fecha);
        var nueva = new ProgramadoOcurrenciaRecord
        {
            Id = Guid.NewGuid(), UsuarioId = usuarioId, TipoProgramado = tipo, ProgramadoId = programadoId, FechaPrevista = fecha,
            VentanaDesde = desde, VentanaHasta = hasta, Estado = ProgramadoOcurrenciaRecord.EstadoEsperada, FechaActualizacion = DateTime.UtcNow
        };
        if (await InsertarAsync(nueva, ct)) return new EjecucionProgramado(DecisionEjecucion.Esperar, fecha, true);

        // Otro proceso (la sincronización) la registró a la vez: manda su estado.
        var otra = await FilaAsync(tipo, programadoId, fecha, ct);
        return new EjecucionProgramado(
            otra?.Estado is ProgramadoOcurrenciaRecord.EstadoEsperada or ProgramadoOcurrenciaRecord.EstadoVencida
                ? DecisionEjecucion.Esperar : DecisionEjecucion.Hecha, fecha, true);
    }

    public async Task RegistrarCreadaAsync(string tipo, Guid programadoId, Guid usuarioId, string frecuencia, DateTime fechaPrevista,
        Guid? movimientoKashId, CancellationToken ct = default)
    {
        var fecha = fechaPrevista.Date;
        var fila = await _db.ProgramadoOcurrencias.AsTracking()
            .FirstOrDefaultAsync(o => o.TipoProgramado == tipo && o.ProgramadoId == programadoId && o.FechaPrevista == fecha, ct);
        if (fila is not null)
        {
            fila.Estado = ProgramadoOcurrenciaRecord.EstadoCreada;
            fila.MovimientoKashId = movimientoKashId;
            fila.FechaActualizacion = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return;
        }

        var (desde, hasta) = EncajeProgramado.Ventana(frecuencia, fecha);
        await InsertarAsync(new ProgramadoOcurrenciaRecord
        {
            Id = Guid.NewGuid(), UsuarioId = usuarioId, TipoProgramado = tipo, ProgramadoId = programadoId, FechaPrevista = fecha,
            VentanaDesde = desde, VentanaHasta = hasta, Estado = ProgramadoOcurrenciaRecord.EstadoCreada,
            MovimientoKashId = movimientoKashId, FechaActualizacion = DateTime.UtcNow
        }, ct);
    }

    // ---------------------------------------------------------------- Encaje

    public async Task<List<ProgramadoEsperable>> ProgramadosEsperablesAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var vinculadas = await _db.BancaCuentas.AsNoTracking()
            .Where(c => c.UsuarioId == usuarioId && c.CuentaKashId != null)
            .Select(c => c.CuentaKashId!.Value).Distinct().ToListAsync(ct);
        if (vinculadas.Count == 0) return [];
        return (await ProgramadosAsync(usuarioId, ct))
            .Where(p => p.CuentaSalida is { } s && vinculadas.Contains(s) || p.CuentaEntrada is { } e && vinculadas.Contains(e))
            .ToList();
    }

    public async Task<Func<ProgramadoEsperable, DateTime, bool>> DisponibilidadAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var hoy = DateTime.Today;
        var desde = hoy.AddDays(-31);
        var filas = (await _db.ProgramadoOcurrencias.AsNoTracking()
                .Where(o => o.UsuarioId == usuarioId && o.FechaPrevista >= desde)
                .Select(o => new { o.TipoProgramado, o.ProgramadoId, o.FechaPrevista, o.Estado }).ToListAsync(ct))
            .ToDictionary(o => (o.TipoProgramado, o.ProgramadoId, o.FechaPrevista.Date), o => o.Estado);
        return (p, d) => filas.TryGetValue((p.Tipo, p.Id, d.Date), out var estado)
            ? estado == ProgramadoOcurrenciaRecord.EstadoEsperada
            : d.Date >= hoy;
    }

    // ---------------------------------------------------------------- Vencimiento

    public async Task ProcesarVencidasAsync(CancellationToken ct = default)
    {
        var hoy = DateTime.Today;
        var vencidas = await _db.ProgramadoOcurrencias.AsNoTracking()
            .Where(o => o.Estado == ProgramadoOcurrenciaRecord.EstadoEsperada && o.VentanaHasta < hoy)
            .ToListAsync(ct);
        int avisadas = 0, creadas = 0, sinPrograma = 0;
        foreach (var porUsuario in vencidas.GroupBy(o => o.UsuarioId))
        {
            var programados = (await ProgramadosAsync(porUsuario.Key, ct)).ToDictionary(p => (p.Tipo, p.Id));
            foreach (var o in porUsuario)
            {
                try
                {
                    if (!programados.TryGetValue((o.TipoProgramado, o.ProgramadoId), out var p))
                    {
                        // Borrado o desactivado: no hay nada que avisar.
                        await CambiarEstadoAsync(o.Id, ProgramadoOcurrenciaRecord.EstadoVencida, ct);
                        sinPrograma++;
                        continue;
                    }

                    var estado = await EstadoCuentasAsync(Cuentas(p), ct);
                    if (!estado.Values.Any(e => e.Sana))
                    {
                        // Sin banco que lo confirme: el programado lo crea como siempre (y la marca como creada).
                        await EjecutarAsync(p, o.FechaPrevista, ct);
                        creadas++;
                    }
                    else if (estado.Values.Where(e => e.Sana).All(e => e.UltimaLectura?.Date > o.VentanaHasta.Date))
                    {
                        await CambiarEstadoAsync(o.Id, ProgramadoOcurrenciaRecord.EstadoVencida, ct);
                        await AvisarVencidoAsync(o.UsuarioId, p, o.FechaPrevista, ct);
                        avisadas++;
                    }
                    // Si no, el banco aún no ha leído después de la ventana: el cargo podría llegar. Mañana se mira otra vez.
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "No se pudo procesar la ocurrencia vencida {OcurrenciaId}", o.Id);
                }
            }
        }
        _logger.LogInformation("Ocurrencias vencidas: {Avisadas} avisadas, {Creadas} creadas sin banco, {SinPrograma} sin programado",
            avisadas, creadas, sinPrograma);
    }

    private async Task EjecutarAsync(ProgramadoEsperable p, DateTime fecha, CancellationToken ct)
    {
        switch (p.Tipo)
        {
            case TipoProgramado.Gasto:
                await _sender.Send(new ExecuteGastoProgramadoCommand(p.Id, fecha), ct);
                break;
            case TipoProgramado.Ingreso:
                // El de ingresos se busca por el id de su job de Hangfire, no por el del programado.
                var id = IngresoProgramadoId.CreateFromDatabase(p.Id);
                var jobId = await _db.Set<IngresoProgramado>().AsNoTracking().Where(i => i.Id == id).Select(i => i.HangfireJobId).FirstOrDefaultAsync(ct);
                if (Guid.TryParse(jobId, out var hangfireId))
                    await _sender.Send(new ExecuteIngresoProgramadoCommand(hangfireId, fecha), ct);
                break;
            default:
                await _sender.Send(new ExecuteTraspasoProgramadoCommand(p.Id, fecha), ct);
                break;
        }
    }

    private async Task CambiarEstadoAsync(Guid ocurrenciaId, string estado, CancellationToken ct) =>
        await _db.ProgramadoOcurrencias.Where(o => o.Id == ocurrenciaId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Estado, estado).SetProperty(o => o.FechaActualizacion, DateTime.UtcNow), ct);

    // ---------------------------------------------------------------- Avisos

    public async Task AvisarRecibidoAsync(Guid usuarioId, ProgramadoEsperable programado, decimal importe, DateTime fecha, CancellationToken ct = default)
    {
        await AvisarAsync(usuarioId, programado,
            "Recibo recibido",
            $"Ha llegado del banco «{programado.Nombre}» por {importe:N2} € el {fecha:dd/MM/yyyy}.",
            $"El banco ha cobrado o abonado «{programado.Nombre}» por <strong>{importe:N2} €</strong> el {fecha:dd/MM/yyyy}. Ya está registrado en Kash con la clasificación del programado.",
            ct);
    }

    private Task AvisarVencidoAsync(Guid usuarioId, ProgramadoEsperable programado, DateTime fechaPrevista, CancellationToken ct) =>
        AvisarAsync(usuarioId, programado,
            "Recibo vencido",
            $"«{programado.Nombre}» estaba previsto para el {fechaPrevista:dd/MM/yyyy} y no ha llegado del banco.",
            $"«{programado.Nombre}» estaba previsto para el {fechaPrevista:dd/MM/yyyy} por {programado.Importe:N2} € y el banco no lo ha cobrado ni abonado. No se ha registrado nada: revisa si el recibo cambió o se canceló.",
            ct);

    /// <summary>Push y email; un fallo aquí no deshace nada (solo se registra).</summary>
    private async Task AvisarAsync(Guid usuarioId, ProgramadoEsperable programado, string titulo, string cuerpoPush, string cuerpoEmail, CancellationToken ct)
    {
        var url = programado.Tipo switch { TipoProgramado.Gasto => "/gastos", TipoProgramado.Ingreso => "/ingresos", _ => "/traspasos" };
        try
        {
            await _push.EnviarAsync(usuarioId, new NotificacionPush(titulo, cuerpoPush, url, $"programado-{programado.Id:N}", TipoAvisoPush.Programados), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "No se pudo enviar el push de la ocurrencia del programado {ProgramadoId}", programado.Id);
        }

        try
        {
            var id = UsuarioId.CreateFromDatabase(usuarioId);
            var usuario = await _db.Set<Usuario>().AsNoTracking().Where(u => u.Id == id)
                .Select(u => new { u.Correo, u.Nombre }).FirstOrDefaultAsync(ct);
            if (usuario is null) return;
            var html = $@"
            <html>
                <body style='font-family: Arial, sans-serif; font-size: 16px; color: #333; line-height: 1.6;'>
                    <div style='max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #eee; border-radius: 8px;'>
                        <h1 style='text-align: center;'>{titulo}</h1>
                        <p>Hola <strong>{usuario.Nombre?.Value}</strong>,</p>
                        <p>{cuerpoEmail}</p>
                        <p style='font-size: 14px; color: #777;'>Este es un mensaje automático de Kash.</p>
                    </div>
                </body>
            </html>";
            _email.EnqueueEmail(new EmailMessage(usuario.Correo.Value, $"{titulo} - Kash", html));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "No se pudo enviar el email de la ocurrencia del programado {ProgramadoId}", programado.Id);
        }
    }

    // ---------------------------------------------------------------- Datos

    private Task<ProgramadoOcurrenciaRecord?> FilaAsync(string tipo, Guid programadoId, DateTime fecha, CancellationToken ct) =>
        _db.ProgramadoOcurrencias.AsNoTracking()
            .FirstOrDefaultAsync(o => o.TipoProgramado == tipo && o.ProgramadoId == programadoId && o.FechaPrevista == fecha, ct);

    /// <summary>Inserta la fila; false si ya existía (índice único): otro proceso se adelantó.</summary>
    private async Task<bool> InsertarAsync(ProgramadoOcurrenciaRecord fila, CancellationToken ct)
    {
        var entrada = _db.ProgramadoOcurrencias.Add(fila);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            entrada.State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>
    /// Por cuenta de Kash vinculada: si alguna de sus conexiones está sana (no caducada, vigente y sin error en la
    /// última lectura) y la última lectura de esas cuentas. Las cuentas sin banco no aparecen.
    /// </summary>
    private async Task<Dictionary<Guid, (bool Sana, DateTime? UltimaLectura)>> EstadoCuentasAsync(IReadOnlyList<Guid> cuentas, CancellationToken ct)
    {
        var ahora = DateTime.UtcNow;
        var filas = await (
                from c in _db.BancaCuentas.AsNoTracking()
                join x in _db.BancaConexiones.AsNoTracking() on c.ConexionId equals x.Id
                where c.CuentaKashId != null && cuentas.Contains(c.CuentaKashId!.Value)
                select new { Kash = c.CuentaKashId!.Value, Sana = !x.Caducada && x.ValidaHasta > ahora && x.Error == null, c.UltimaLectura })
            .ToListAsync(ct);
        return filas.GroupBy(f => f.Kash).ToDictionary(g => g.Key, g => (
            g.Any(f => f.Sana),
            g.Where(f => f.Sana).Max(f => f.UltimaLectura)));
    }

    private static List<Guid> Cuentas(ProgramadoEsperable p) =>
        new[] { p.CuentaSalida, p.CuentaEntrada }.Where(c => c is not null).Select(c => c!.Value).ToList();

    /// <summary>Programados activos del usuario (sin los intereses de cuentas remuneradas, que se calculan al ejecutar), con el nombre que se le enseña (concepto, o descripción del traspaso).</summary>
    private async Task<List<ProgramadoEsperable>> ProgramadosAsync(Guid usuarioId, CancellationToken ct)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var gastos = await _db.Set<GastoProgramado>().AsNoTracking().Where(g => g.UsuarioId == usuario && g.Activo)
            .Select(g => new { g.Id, g.Importe, g.ImporteVariable, g.MargenImporte, g.Huella, g.Frecuencia, g.FechaEjecucion, g.CuentaId, g.ConceptoId })
            .ToListAsync(ct);
        var ingresos = await _db.Set<IngresoProgramado>().AsNoTracking().Where(i => i.UsuarioId == usuario && i.Activo && i.InteresAnual == null)
            .Select(i => new { i.Id, i.Importe, i.ImporteVariable, i.MargenImporte, i.Huella, i.Frecuencia, i.FechaEjecucion, i.CuentaId, i.ConceptoId })
            .ToListAsync(ct);
        var traspasos = await _db.Set<TraspasoProgramado>().AsNoTracking().Where(t => t.UsuarioId == usuario && t.Activo)
            .Select(t => new { t.Id, t.Importe, t.ImporteVariable, t.MargenImporte, t.Huella, t.Frecuencia, t.FechaEjecucion, t.CuentaOrigenId, t.CuentaDestinoId, t.Descripcion })
            .ToListAsync(ct);

        var conceptoIds = gastos.Select(g => g.ConceptoId).Concat(ingresos.Select(i => i.ConceptoId)).Distinct().ToList();
        var conceptos = conceptoIds.Count == 0 ? [] : await _db.Set<Concepto>().AsNoTracking().Where(c => conceptoIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Nombre }).ToDictionaryAsync(c => c.Id.Value, c => c.Nombre.Value, ct);
        var destinos = traspasos.Select(t => t.CuentaDestinoId).Distinct().ToList();
        var cuentas = destinos.Count == 0 ? [] : await _db.Set<Cuenta>().AsNoTracking().Where(c => destinos.Contains(c.Id))
            .Select(c => new { c.Id, c.Nombre }).ToDictionaryAsync(c => c.Id.Value, c => c.Nombre.Value, ct);

        return gastos.Select(g => new ProgramadoEsperable(TipoProgramado.Gasto, g.Id.Value,
                    conceptos.GetValueOrDefault(g.ConceptoId.Value) ?? "Gasto programado", g.Importe.Valor, g.ImporteVariable, g.MargenImporte,
                    g.Huella, g.Frecuencia.Value, g.FechaEjecucion, g.CuentaId.Value, null))
            .Concat(ingresos.Select(i => new ProgramadoEsperable(TipoProgramado.Ingreso, i.Id.Value,
                    conceptos.GetValueOrDefault(i.ConceptoId.Value) ?? "Ingreso programado", i.Importe.Valor, i.ImporteVariable, i.MargenImporte,
                    i.Huella, i.Frecuencia.Value, i.FechaEjecucion, null, i.CuentaId.Value)))
            .Concat(traspasos.Select(t => new ProgramadoEsperable(TipoProgramado.Traspaso, t.Id.Value,
                    !string.IsNullOrWhiteSpace(t.Descripcion?._Value) ? t.Descripcion.Value._Value!
                        : $"Traspaso a {cuentas.GetValueOrDefault(t.CuentaDestinoId.Value) ?? "otra cuenta"}",
                    t.Importe.Valor, t.ImporteVariable, t.MargenImporte, t.Huella, t.Frecuencia.Value, t.FechaEjecucion,
                    t.CuentaOrigenId.Value, t.CuentaDestinoId.Value)))
            .ToList();
    }
}
