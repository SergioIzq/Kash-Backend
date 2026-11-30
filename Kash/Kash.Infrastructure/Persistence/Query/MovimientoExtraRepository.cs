using Dapper;
using Kash.Shared.Application.Dtos;
using SergioIzq.Infrastructure.Kernel.Persistence;
using ApplicationInterface = Kash.Application.Interfaces;

namespace Kash.Infrastructure.Persistence.Query;

public sealed class MovimientoExtraRepository : ApplicationInterface.IMovimientoExtraRepository
{
    private readonly IDbConnectionFactory _dbConnectionFactory;

    public MovimientoExtraRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    private const string Columnas = @"
        e.id_movimiento AS MovimientoId,
        e.tipo AS Tipo,
        e.etiquetas AS Etiquetas,
        e.adjunto_url AS AdjuntoUrl,
        e.id_persona AS PersonaId,
        e.importe_persona AS ImportePersona,
        e.liquidado AS Liquidado";

    // Solo se aceptan estos dos valores en `tipo`; se usa para elegir la tabla de origen.
    private static string TablaDe(string tipo) => tipo == "ingreso" ? "ingresos" : "gastos";

    public async Task<IReadOnlyList<MovimientoExtraDto>> GetByUsuarioAsync(Guid usuarioId, string tipo, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var sql = $"SELECT {Columnas} FROM movimientos_extra e WHERE e.id_usuario = @UsuarioId AND e.tipo = @Tipo AND e.id_movimiento NOT IN (SELECT id FROM {TablaDe(tipo)} WHERE deleted_at IS NOT NULL)";
        var filas = await connection.QueryAsync<MovimientoExtraDto>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId, Tipo = tipo }, cancellationToken: cancellationToken));
        return filas.ToList();
    }

    public async Task<MovimientoExtraDto?> GetAsync(Guid usuarioId, string tipo, Guid movimientoId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var sql = $"SELECT {Columnas} FROM movimientos_extra e WHERE e.id_usuario = @UsuarioId AND e.tipo = @Tipo AND e.id_movimiento = @MovimientoId";
        return await connection.QueryFirstOrDefaultAsync<MovimientoExtraDto>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId, Tipo = tipo, MovimientoId = movimientoId }, cancellationToken: cancellationToken));
    }

    public async Task<bool> GuardarAsync(Guid usuarioId, string tipo, Guid movimientoId, string? etiquetas, Guid? personaId, decimal? importePersona, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        // INSERT ... SELECT desde la tabla del movimiento: si no existe o es de otro usuario no inserta nada.
        // Una deuda ya reembolsada conserva su persona e importe para evitar duplicar el ingreso.
        var sql = $@"
            INSERT INTO movimientos_extra (id_movimiento, tipo, id_usuario, etiquetas, id_persona, importe_persona, liquidado, fecha_actualizacion)
            SELECT m.id, @Tipo, m.id_usuario, @Etiquetas, @PersonaId, @ImportePersona, 0, UTC_TIMESTAMP()
            FROM {TablaDe(tipo)} m
            WHERE m.id = @MovimientoId AND m.id_usuario = @UsuarioId AND m.deleted_at IS NULL
            ON DUPLICATE KEY UPDATE
                etiquetas = VALUES(etiquetas),
                liquidado = IF(movimientos_extra.id_ingreso_reembolso IS NOT NULL, movimientos_extra.liquidado, IF(movimientos_extra.id_persona <=> VALUES(id_persona) AND movimientos_extra.importe_persona <=> VALUES(importe_persona), movimientos_extra.liquidado, 0)),
                id_persona = IF(movimientos_extra.id_ingreso_reembolso IS NULL, VALUES(id_persona), movimientos_extra.id_persona),
                importe_persona = IF(movimientos_extra.id_ingreso_reembolso IS NULL, VALUES(importe_persona), movimientos_extra.importe_persona),
                fecha_actualizacion = UTC_TIMESTAMP()";

        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Tipo = tipo,
            Etiquetas = etiquetas,
            PersonaId = personaId,
            ImportePersona = importePersona,
            MovimientoId = movimientoId,
            UsuarioId = usuarioId
        }, cancellationToken: cancellationToken));

        return await ExisteConParteCompartidaAsync(usuarioId, tipo, movimientoId, personaId, importePersona, cancellationToken);
    }

    public async Task<bool> GuardarAdjuntoAsync(Guid usuarioId, string tipo, Guid movimientoId, string adjuntoUrl, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var sql = $@"
            INSERT INTO movimientos_extra (id_movimiento, tipo, id_usuario, adjunto_url, liquidado, fecha_actualizacion)
            SELECT m.id, @Tipo, m.id_usuario, @AdjuntoUrl, 0, UTC_TIMESTAMP()
            FROM {TablaDe(tipo)} m
            WHERE m.id = @MovimientoId AND m.id_usuario = @UsuarioId AND m.deleted_at IS NULL
            ON DUPLICATE KEY UPDATE adjunto_url = VALUES(adjunto_url), fecha_actualizacion = UTC_TIMESTAMP()";

        var afectadas = await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Tipo = tipo,
            AdjuntoUrl = adjuntoUrl,
            MovimientoId = movimientoId,
            UsuarioId = usuarioId
        }, cancellationToken: cancellationToken));
        return afectadas > 0;
    }

    public async Task<IReadOnlyList<SaldoPersonaDto>> GetSaldosPersonasAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = @"
            SELECT
                e.id_persona AS PersonaId,
                COALESCE(p.nombre, '') AS PersonaNombre,
                SUM(e.importe_persona) AS Pendiente,
                COUNT(*) AS NumeroGastos
            FROM movimientos_extra e
            INNER JOIN gastos g ON g.id = e.id_movimiento AND g.id_usuario = e.id_usuario AND g.deleted_at IS NULL
            LEFT JOIN personas p ON p.id = e.id_persona
            WHERE e.id_usuario = @UsuarioId
              AND e.tipo = 'gasto'
              AND e.id_persona IS NOT NULL
              AND e.importe_persona > 0
              AND e.liquidado = 0
            GROUP BY e.id_persona, p.nombre
            ORDER BY Pendiente DESC";
        var filas = await connection.QueryAsync<SaldoPersonaDto>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId }, cancellationToken: cancellationToken));
        return filas.ToList();
    }

    public async Task<int> LiquidarPersonaAsync(Guid usuarioId, Guid personaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        const string gastosSql = @"
            SELECT
                e.id_movimiento AS MovimientoId,
                e.importe_persona AS ImportePersona,
                g.descripcion AS Descripcion,
                g.id_concepto AS ConceptoId,
                g.id_cuenta AS CuentaId,
                g.id_forma_pago AS FormaPagoId
            FROM movimientos_extra e
            INNER JOIN gastos g ON g.id = e.id_movimiento AND g.id_usuario = e.id_usuario AND g.deleted_at IS NULL
            WHERE e.id_usuario = @UsuarioId
              AND e.tipo = 'gasto'
              AND e.id_persona = @PersonaId
              AND e.importe_persona > 0
              AND e.liquidado = 0
              AND e.id_ingreso_reembolso IS NULL
            ORDER BY e.id_movimiento
            FOR UPDATE";

        var gastos = (await connection.QueryAsync<GastoCompartidoPendiente>(
            new CommandDefinition(gastosSql, new { UsuarioId = usuarioId, PersonaId = personaId }, transaction, cancellationToken: cancellationToken)))
            .ToList();

        if (gastos.Count == 0)
        {
            transaction.Commit();
            return 0;
        }

        var reembolsos = gastos.Select(gasto => new ReembolsoPendiente(
            gasto.MovimientoId,
            Guid.NewGuid(),
            gasto.ImportePersona,
            CrearDescripcionReembolso(gasto.Descripcion),
            gasto.ConceptoId,
            personaId,
            gasto.CuentaId,
            gasto.FormaPagoId,
            usuarioId)).ToList();

        const string insertarIngresosSql = @"
            INSERT INTO ingresos
                (id, importe, fecha, descripcion, id_concepto, id_cliente, id_persona, id_cuenta, id_forma_pago, id_usuario, fecha_creacion)
            VALUES
                (@IngresoId, @ImportePersona, UTC_TIMESTAMP(), @Descripcion, @ConceptoId, NULL, @PersonaId, @CuentaId, @FormaPagoId, @UsuarioId, UTC_TIMESTAMP())";

        var ingresosInsertados = await connection.ExecuteAsync(
            new CommandDefinition(insertarIngresosSql, reembolsos, transaction, cancellationToken: cancellationToken));
        if (ingresosInsertados != reembolsos.Count)
            throw new InvalidOperationException("No se pudieron crear todos los ingresos de reembolso.");

        var saldosPorCuenta = reembolsos
            .GroupBy(reembolso => reembolso.CuentaId)
            .Select(grupo => new
            {
                CuentaId = grupo.Key,
                Importe = grupo.Sum(reembolso => reembolso.ImportePersona)
            })
            .ToList();

        const string actualizarSaldoSql = @"
            UPDATE cuentas
            SET saldo = saldo + @Importe
            WHERE id = @CuentaId AND id_usuario = @UsuarioId";

        var cuentasActualizadas = await connection.ExecuteAsync(
            new CommandDefinition(actualizarSaldoSql, saldosPorCuenta.Select(saldo => new
            {
                saldo.CuentaId,
                saldo.Importe,
                UsuarioId = usuarioId
            }), transaction, cancellationToken: cancellationToken));
        if (cuentasActualizadas != saldosPorCuenta.Count)
            throw new InvalidOperationException("No se pudieron actualizar todos los saldos de las cuentas de los reembolsos.");

        const string marcarLiquidadosSql = @"
            UPDATE movimientos_extra
            SET liquidado = 1, id_ingreso_reembolso = @IngresoId, fecha_actualizacion = UTC_TIMESTAMP()
            WHERE id_usuario = @UsuarioId
              AND tipo = 'gasto'
              AND id_movimiento = @MovimientoId
              AND id_persona = @PersonaId
              AND liquidado = 0
              AND id_ingreso_reembolso IS NULL";

        var gastosLiquidados = await connection.ExecuteAsync(
            new CommandDefinition(marcarLiquidadosSql, reembolsos, transaction, cancellationToken: cancellationToken));
        if (gastosLiquidados != reembolsos.Count)
            throw new InvalidOperationException("No se pudieron marcar como liquidados todos los gastos reembolsados.");

        transaction.Commit();
        return reembolsos.Count;
    }

    public async Task<IReadOnlyList<EtiquetaGastoFila>> GetEtiquetasGastosAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = @"
            SELECT e.etiquetas AS Etiquetas, g.importe AS Importe
            FROM movimientos_extra e
            INNER JOIN gastos g ON g.id = e.id_movimiento AND g.id_usuario = e.id_usuario AND g.deleted_at IS NULL
            WHERE e.id_usuario = @UsuarioId AND e.tipo = 'gasto' AND e.etiquetas IS NOT NULL AND e.etiquetas <> ''";
        var filas = await connection.QueryAsync<EtiquetaGastoFila>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId }, cancellationToken: cancellationToken));
        return filas.ToList();
    }

    private static string CrearDescripcionReembolso(string? descripcionGasto)
    {
        const string prefijo = "Reembolso de gasto compartido";
        var descripcion = string.IsNullOrWhiteSpace(descripcionGasto)
            ? prefijo
            : $"{prefijo}: {descripcionGasto.Trim()}";
        return descripcion.Length <= 200 ? descripcion : descripcion[..200];
    }

    private async Task<bool> ExisteConParteCompartidaAsync(Guid usuarioId, string tipo, Guid movimientoId, Guid? personaId, decimal? importePersona, CancellationToken cancellationToken)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = @"
            SELECT COUNT(*)
            FROM movimientos_extra
            WHERE id_usuario = @UsuarioId
              AND tipo = @Tipo
              AND id_movimiento = @MovimientoId
              AND id_persona <=> @PersonaId
              AND importe_persona <=> @ImportePersona";
        var n = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId, Tipo = tipo, MovimientoId = movimientoId, PersonaId = personaId, ImportePersona = importePersona }, cancellationToken: cancellationToken));
        return n > 0;
    }

    private sealed record GastoCompartidoPendiente(
        Guid MovimientoId,
        decimal ImportePersona,
        string? Descripcion,
        Guid ConceptoId,
        Guid CuentaId,
        Guid FormaPagoId);

    private sealed record ReembolsoPendiente(
        Guid MovimientoId,
        Guid IngresoId,
        decimal ImportePersona,
        string Descripcion,
        Guid ConceptoId,
        Guid PersonaId,
        Guid CuentaId,
        Guid FormaPagoId,
        Guid UsuarioId);
}
