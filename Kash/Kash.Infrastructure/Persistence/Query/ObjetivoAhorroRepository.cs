using Dapper;
using Kash.Shared.Application.Dtos;
using SergioIzq.Infrastructure.Kernel.Persistence;
using ApplicationInterface = Kash.Application.Interfaces;

namespace Kash.Infrastructure.Persistence.Query;

public sealed class ObjetivoAhorroRepository : ApplicationInterface.IObjetivoAhorroRepository
{
    private readonly IDbConnectionFactory _dbConnectionFactory;

    public ObjetivoAhorroRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<IReadOnlyList<ObjetivoAhorroDto>> GetByUsuarioAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        // Con cuenta ligada, lo ahorrado es el saldo de esa cuenta (se mueve solo con el banco o los movimientos).
        const string sql = @"
            SELECT o.id AS Id, o.nombre AS Nombre, o.importe_objetivo AS ImporteObjetivo,
                   COALESCE(c.saldo, o.importe_ahorrado) AS ImporteAhorrado,
                   o.fecha_limite AS FechaLimite, o.fecha_creacion AS FechaCreacion,
                   c.id AS CuentaId, c.nombre AS CuentaNombre
            FROM objetivos_ahorro o
            LEFT JOIN cuentas c ON c.id = o.id_cuenta AND c.id_usuario = o.id_usuario
            WHERE o.id_usuario = @UsuarioId
            ORDER BY (COALESCE(c.saldo, o.importe_ahorrado) >= o.importe_objetivo), o.fecha_limite IS NULL, o.fecha_limite, o.fecha_creacion";
        var filas = await connection.QueryAsync<ObjetivoAhorroDto>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId }, cancellationToken: cancellationToken));
        return filas.ToList();
    }

    public async Task<Guid> CrearAsync(Guid usuarioId, string nombre, decimal importeObjetivo, decimal importeAhorrado, DateTime? fechaLimite, Guid? cuentaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var id = Guid.NewGuid();
        const string sql = @"
            INSERT INTO objetivos_ahorro (id, id_usuario, nombre, importe_objetivo, importe_ahorrado, fecha_limite, fecha_creacion, id_cuenta)
            VALUES (@Id, @UsuarioId, @Nombre, @ImporteObjetivo, @ImporteAhorrado, @FechaLimite, UTC_TIMESTAMP(), @CuentaId)";
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Id = id,
            UsuarioId = usuarioId,
            Nombre = nombre,
            ImporteObjetivo = importeObjetivo,
            ImporteAhorrado = importeAhorrado,
            FechaLimite = fechaLimite,
            CuentaId = cuentaId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task<bool> ActualizarAsync(Guid usuarioId, Guid id, string nombre, decimal importeObjetivo, decimal importeAhorrado, DateTime? fechaLimite, Guid? cuentaId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = @"
            UPDATE objetivos_ahorro
            SET nombre = @Nombre, importe_objetivo = @ImporteObjetivo, importe_ahorrado = @ImporteAhorrado, fecha_limite = @FechaLimite, id_cuenta = @CuentaId
            WHERE id = @Id AND id_usuario = @UsuarioId";
        var afectadas = await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Id = id,
            UsuarioId = usuarioId,
            Nombre = nombre,
            ImporteObjetivo = importeObjetivo,
            ImporteAhorrado = importeAhorrado,
            FechaLimite = fechaLimite,
            CuentaId = cuentaId
        }, cancellationToken: cancellationToken));
        return afectadas > 0 || await ExisteAsync(usuarioId, id, cancellationToken);
    }

    public async Task<bool> AportarAsync(Guid usuarioId, Guid id, decimal importe, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = @"
            UPDATE objetivos_ahorro
            SET importe_ahorrado = GREATEST(0, importe_ahorrado + @Importe)
            WHERE id = @Id AND id_usuario = @UsuarioId";
        var afectadas = await connection.ExecuteAsync(
            new CommandDefinition(sql, new { Id = id, UsuarioId = usuarioId, Importe = importe }, cancellationToken: cancellationToken));
        return afectadas > 0 || await ExisteAsync(usuarioId, id, cancellationToken);
    }

    public async Task<bool> EliminarAsync(Guid usuarioId, Guid id, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = "DELETE FROM objetivos_ahorro WHERE id = @Id AND id_usuario = @UsuarioId";
        var afectadas = await connection.ExecuteAsync(
            new CommandDefinition(sql, new { Id = id, UsuarioId = usuarioId }, cancellationToken: cancellationToken));
        return afectadas > 0;
    }

    private async Task<bool> ExisteAsync(Guid usuarioId, Guid id, CancellationToken cancellationToken)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = "SELECT COUNT(*) FROM objetivos_ahorro WHERE id = @Id AND id_usuario = @UsuarioId";
        var n = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(sql, new { Id = id, UsuarioId = usuarioId }, cancellationToken: cancellationToken));
        return n > 0;
    }
}
