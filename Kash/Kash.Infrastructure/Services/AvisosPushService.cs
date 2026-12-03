using System.Globalization;
using Dapper;
using Hangfire;
using Hangfire.Storage;
using Kash.Application.Interfaces;
using Kash.Infrastructure.Persistence.Command;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SergioIzq.Infrastructure.Kernel.Persistence;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Avisos push que lanzan los jobs de Hangfire (registrados en Program.cs, en hora de Madrid).
/// Solo se calculan para usuarios con algún dispositivo suscrito, y los textos no llevan importes porque se ven en
/// la pantalla de bloqueo.
/// </summary>
public sealed class AvisosPushService : IAvisosPushService
{
    private const decimal UmbralAviso = 0.8m;
    private static readonly TimeSpan RetencionAvisos = TimeSpan.FromDays(120);
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    private readonly IDbConnectionFactory _conexiones;
    private readonly KashDbContext _db;
    private readonly IPushService _push;
    private readonly JobStorage _hangfire;
    private readonly ILogger<AvisosPushService> _logger;

    public AvisosPushService(IDbConnectionFactory conexiones, KashDbContext db, IPushService push, JobStorage hangfire, ILogger<AvisosPushService> logger)
    {
        _conexiones = conexiones;
        _db = db;
        _push = push;
        _hangfire = hangfire;
        _logger = logger;
    }

    /// <summary>Zona horaria de los usuarios (los movimientos se apuntan con fecha local española).</summary>
    public static TimeZoneInfo ZonaHoraria { get; } = CrearZona();

    private static TimeZoneInfo CrearZona()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Local; }
    }

    private static DateTime Hoy => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, ZonaHoraria).Date;

    // ------------------------------------------------------------------------------------------- Presupuestos

    public async Task RevisarPresupuestosAsync(CancellationToken ct = default)
    {
        if (_push.ClavePublica is null) return;

        var hoy = Hoy;
        var desde = new DateTime(hoy.Year, hoy.Month, 1);
        var hasta = desde.AddMonths(1);

        // Gastado este mes en cada categoría con presupuesto, solo para quien recibe notificaciones.
        const string sql = @"
            SELECT p.id_usuario AS UsuarioId, p.id_categoria AS CategoriaId, COALESCE(cat.nombre, '') AS Categoria,
                   p.importe_mensual AS Presupuesto, COALESCE(SUM(g.importe), 0) AS Gastado
            FROM presupuestos_categoria p
            LEFT JOIN categorias cat ON cat.id = p.id_categoria
            LEFT JOIN conceptos con ON con.id_categoria = p.id_categoria AND con.id_usuario = p.id_usuario
            LEFT JOIN gastos g ON g.id_concepto = con.id AND g.id_usuario = p.id_usuario AND g.deleted_at IS NULL
                                AND g.fecha >= @Desde AND g.fecha < @Hasta
            WHERE p.importe_mensual > 0
              AND p.id_usuario IN (SELECT DISTINCT id_usuario FROM push_suscripciones)
            GROUP BY p.id_usuario, p.id_categoria, cat.nombre, p.importe_mensual
            HAVING COALESCE(SUM(g.importe), 0) >= p.importe_mensual * @Umbral";

        List<FilaPresupuesto> filas;
        using (var conexion = _conexiones.CreateConnection())
        {
            filas = (await conexion.QueryAsync<FilaPresupuesto>(new CommandDefinition(sql,
                new { Desde = desde, Hasta = hasta, Umbral = UmbralAviso }, cancellationToken: ct))).ToList();
        }

        var mes = desde.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var enviados = 0;
        foreach (var f in filas)
        {
            var superado = f.Gastado >= f.Presupuesto;
            var porcentaje = (int)Math.Floor(f.Gastado / f.Presupuesto * 100);
            var nombre = string.IsNullOrWhiteSpace(f.Categoria) ? "una categoría" : f.Categoria;
            var clave = $"presupuesto:{f.CategoriaId:N}:{mes}:{(superado ? 100 : 80)}";

            var notificacion = superado
                ? new NotificacionPush($"Has superado el presupuesto de {nombre}",
                    $"Llevas el {porcentaje} % de lo previsto para este mes.", "/presupuestos", $"presupuesto-{f.CategoriaId:N}", TipoAvisoPush.Presupuesto)
                : new NotificacionPush($"{nombre}: {porcentaje} % del presupuesto",
                    "Te acercas al límite que te pusiste para este mes.", "/presupuestos", $"presupuesto-{f.CategoriaId:N}", TipoAvisoPush.Presupuesto);

            enviados += await _push.EnviarUnaVezAsync(f.UsuarioId, clave, notificacion, ct) > 0 ? 1 : 0;
            // Si se pasa del 100 % de golpe, el aviso del 80 % ya no tiene sentido: se marca como dado.
            if (superado)
                await MarcarSinEnviarAsync(f.UsuarioId, $"presupuesto:{f.CategoriaId:N}:{mes}:80", ct);
        }

        if (enviados > 0)
            _logger.LogInformation("Avisos de presupuesto enviados: {Enviados} de {Candidatos}", enviados, filas.Count);
    }

    // ------------------------------------------------------------------------------------------- Programados

    public async Task AvisarProgramadosDeMananaAsync(CancellationToken ct = default)
    {
        if (_push.ClavePublica is null) return;

        // La próxima ejecución real la sabe Hangfire (cron según la frecuencia), no la fecha de inicio guardada.
        var manana = Hoy.AddDays(1);
        var desdeUtc = TimeZoneInfo.ConvertTimeToUtc(manana, ZonaHoraria);
        var hastaUtc = TimeZoneInfo.ConvertTimeToUtc(manana.AddDays(1), ZonaHoraria);

        HashSet<Guid> deManana;
        using (var conexionHangfire = _hangfire.GetConnection())
        {
            deManana = conexionHangfire.GetRecurringJobs()
                .Where(j => j.NextExecution is { } n && n >= desdeUtc && n < hastaUtc)
                .Select(j => Guid.TryParse(j.Id, out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)
                .ToHashSet();
        }
        if (deManana.Count == 0) return;

        const string sql = @"
            SELECT gp.hangfire_job_id AS JobId, gp.id_usuario AS UsuarioId, COALESCE(con.nombre, '') AS Concepto, 1 AS EsGasto
            FROM gastos_programados gp
            LEFT JOIN conceptos con ON con.id = gp.id_concepto
            WHERE gp.activo = 1 AND gp.id_usuario IN (SELECT DISTINCT id_usuario FROM push_suscripciones)
            UNION ALL
            SELECT ip.hangfire_job_id, ip.id_usuario, COALESCE(con.nombre, ''), 0
            FROM ingresos_programados ip
            LEFT JOIN conceptos con ON con.id = ip.id_concepto
            WHERE ip.activo = 1 AND ip.id_usuario IN (SELECT DISTINCT id_usuario FROM push_suscripciones)";

        List<FilaProgramado> programados;
        using (var conexion = _conexiones.CreateConnection())
        {
            programados = (await conexion.QueryAsync<FilaProgramado>(new CommandDefinition(sql, cancellationToken: ct)))
                .Where(p => Guid.TryParse(p.JobId, out var job) && deManana.Contains(job))
                .ToList();
        }

        var clave = $"programados:{manana:yyyy-MM-dd}";
        foreach (var grupo in programados.GroupBy(p => p.UsuarioId))
        {
            var lista = grupo.ToList();
            var gastos = lista.Count(p => p.EsGasto);
            var url = gastos == 0 ? "/ingresos-programados" : "/gastos-programados";

            NotificacionPush notificacion;
            if (lista.Count == 1)
            {
                var p = lista[0];
                var concepto = string.IsNullOrWhiteSpace(p.Concepto) ? (p.EsGasto ? "un gasto programado" : "un ingreso programado") : p.Concepto;
                notificacion = new NotificacionPush(p.EsGasto ? $"Mañana se cobra {concepto}" : $"Mañana se ingresa {concepto}",
                    "Se registrará automáticamente en tu cuenta.", url, "programados-manana", TipoAvisoPush.Programados);
            }
            else
            {
                var nombres = lista.Select(p => p.Concepto).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
                var cuerpo = nombres.Count switch
                {
                    0 => "Se registrarán automáticamente en tus cuentas.",
                    <= 3 => Enumerar(nombres) + ".",
                    _ => $"{string.Join(", ", nombres.Take(2))} y {nombres.Count - 2} más."
                };
                notificacion = new NotificacionPush($"Mañana tienes {lista.Count} movimientos programados", cuerpo, url,
                    "programados-manana", TipoAvisoPush.Programados);
            }

            await _push.EnviarUnaVezAsync(grupo.Key, clave, notificacion, ct);
        }
    }

    // ------------------------------------------------------------------------------------------- Resumen mensual

    public async Task EnviarResumenMensualAsync(CancellationToken ct = default)
    {
        // Limpieza de avisos antiguos (sus claves llevan mes o día: pasado un tiempo no se repetirían igualmente).
        var limite = DateTime.UtcNow - RetencionAvisos;
        await _db.PushAvisosEnviados.Where(a => a.Fecha < limite).ExecuteDeleteAsync(ct);

        if (_push.ClavePublica is null) return;

        var hoy = Hoy;
        var hasta = new DateTime(hoy.Year, hoy.Month, 1);
        var desde = hasta.AddMonths(-1);

        // Solo a quien tuvo movimientos el mes pasado: un resumen vacío no aporta nada.
        const string sql = @"
            SELECT u.id_usuario AS UsuarioId,
                   (SELECT COALESCE(SUM(g.importe), 0) FROM gastos g
                     WHERE g.id_usuario = u.id_usuario AND g.deleted_at IS NULL AND g.fecha >= @Desde AND g.fecha < @Hasta) AS Gastos,
                   (SELECT COALESCE(SUM(i.importe), 0) FROM ingresos i
                     WHERE i.id_usuario = u.id_usuario AND i.deleted_at IS NULL AND i.fecha >= @Desde AND i.fecha < @Hasta) AS Ingresos
            FROM (SELECT DISTINCT id_usuario FROM push_suscripciones) u";

        List<FilaResumen> filas;
        using (var conexion = _conexiones.CreateConnection())
        {
            filas = (await conexion.QueryAsync<FilaResumen>(new CommandDefinition(sql, new { Desde = desde, Hasta = hasta }, cancellationToken: ct)))
                .Where(f => f.Gastos > 0 || f.Ingresos > 0)
                .ToList();
        }

        var nombreMes = desde.ToString("MMMM", Es);
        var clave = $"resumen:{desde:yyyy-MM}";
        foreach (var f in filas)
        {
            // Un porcentaje dice cómo fue el mes sin enseñar cantidades en la pantalla de bloqueo.
            var cuerpo = f.Ingresos <= 0
                ? "Mira en qué se fue el dinero y cómo vas frente a tus presupuestos."
                : f.Gastos <= f.Ingresos
                    ? $"Ahorraste el {Math.Round((f.Ingresos - f.Gastos) / f.Ingresos * 100)} % de lo que ingresaste."
                    : $"Gastaste un {Math.Round((f.Gastos - f.Ingresos) / f.Ingresos * 100)} % más de lo que ingresaste.";

            await _push.EnviarUnaVezAsync(f.UsuarioId, clave,
                new NotificacionPush($"Tu resumen de {nombreMes} está listo", cuerpo, "/resumen-mensual", "resumen-mensual", TipoAvisoPush.Resumen), ct);
        }
    }

    // ------------------------------------------------------------------------------------------- Utilidades

    private async Task MarcarSinEnviarAsync(Guid usuarioId, string clave, CancellationToken ct)
    {
        if (await _db.PushAvisosEnviados.AnyAsync(a => a.UsuarioId == usuarioId && a.Clave == clave, ct)) return;
        _db.PushAvisosEnviados.Add(new() { Id = Guid.NewGuid(), UsuarioId = usuarioId, Clave = clave, Fecha = DateTime.UtcNow });
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { _db.ChangeTracker.Clear(); }
    }

    // ------------------------------------------------------------------------------------------- Programado fallido

    public async Task AvisarProgramadoFallidoAsync(string recurringJobId, CancellationToken ct = default)
    {
        // Gastos/ingresos: job = hangfire_job_id; traspasos: job = id.
        const string sql = @"
            SELECT gp.id_usuario AS UsuarioId, COALESCE(con.nombre, '') AS Concepto, 'gasto' AS Tipo
            FROM gastos_programados gp LEFT JOIN conceptos con ON con.id = gp.id_concepto
            WHERE gp.hangfire_job_id = @JobId
            UNION ALL
            SELECT ip.id_usuario, COALESCE(con.nombre, ''), 'ingreso'
            FROM ingresos_programados ip LEFT JOIN conceptos con ON con.id = ip.id_concepto
            WHERE ip.hangfire_job_id = @JobId
            UNION ALL
            SELECT tp.id_usuario, COALESCE(tp.descripcion, ''), 'traspaso'
            FROM traspasos_programados tp
            WHERE tp.id = @Id";

        FilaFallido? fila;
        using (var conexion = _conexiones.CreateConnection())
        {
            var id = Guid.TryParse(recurringJobId, out var g) ? g : Guid.Empty;
            fila = await conexion.QueryFirstOrDefaultAsync<FilaFallido>(new CommandDefinition(sql, new { JobId = recurringJobId, Id = id }, cancellationToken: ct));
        }
        if (fila is null) return;

        _logger.LogWarning("Programado {Tipo} {JobId} agotó los reintentos; se avisa al usuario {UsuarioId}", fila.Tipo, recurringJobId, fila.UsuarioId);
        if (_push.ClavePublica is null) return;

        var nombre = string.IsNullOrWhiteSpace(fila.Concepto) ? $"un {fila.Tipo} programado" : fila.Concepto;
        var url = fila.Tipo switch { "gasto" => "/gastos-programados", "ingreso" => "/ingresos-programados", _ => "/traspasos-programados" };
        // General: es un fallo que el usuario tiene que ver aunque tenga desactivados los recordatorios de programados.
        await _push.EnviarAsync(fila.UsuarioId, new NotificacionPush($"No se pudo registrar {nombre}",
            "El movimiento programado ha fallado varias veces. Revísalo y regístralo a mano si hace falta.", url, $"programado-fallido-{recurringJobId}"), ct);
    }

    private static string Enumerar(IReadOnlyList<string> xs) =>
        xs.Count == 1 ? xs[0] : $"{string.Join(", ", xs.Take(xs.Count - 1))} y {xs[^1]}";

    // Clases con setters (no records posicionales): Dapper aplica así los type handlers de Guid (binary(16)) y
    // convierte el literal 1/0 de MySQL (BIGINT) a bool.
    private sealed class FilaPresupuesto
    {
        public Guid UsuarioId { get; set; }
        public Guid CategoriaId { get; set; }
        public string Categoria { get; set; } = "";
        public decimal Presupuesto { get; set; }
        public decimal Gastado { get; set; }
    }

    private sealed class FilaProgramado
    {
        public string? JobId { get; set; }
        public Guid UsuarioId { get; set; }
        public string Concepto { get; set; } = "";
        public bool EsGasto { get; set; }
    }

    private sealed class FilaFallido
    {
        public Guid UsuarioId { get; set; }
        public string Concepto { get; set; } = "";
        public string Tipo { get; set; } = "";
    }

    private sealed class FilaResumen
    {
        public Guid UsuarioId { get; set; }
        public decimal Gastos { get; set; }
        public decimal Ingresos { get; set; }
    }
}
