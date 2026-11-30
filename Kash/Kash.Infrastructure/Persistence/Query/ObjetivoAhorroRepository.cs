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
        const string sql = @"
            SELECT id AS Id, nombre AS Nombre, importe_objetivo AS ImporteObjetivo, importe_ahorrado AS ImporteAhorrado,
                   fecha_limite AS FechaLimite, fecha_creacion AS FechaCreacion
            FROM objetivos_ahorro
            WHERE id_usuario = @UsuarioId
            ORDER BY (importe_ahorrado >= importe_objetivo), fecha_limite IS NULL, fecha_limite, fecha_creacion";
        var filas = await connection.QueryAsync<ObjetivoAhorroDto>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId }, cancellationToken: cancellationToken));
        return filas.ToList();
    }

    public async Task<Guid> CrearAsync(Guid usuarioId, string nombre, decimal importeObjetivo, decimal importeAhorrado, DateTime? fechaLimite, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        var id = Guid.NewGuid();
        const string sql = @"
            INSERT INTO objetivos_ahorro (id, id_usuario, nombre, importe_objetivo, importe_ahorrado, fecha_limite, fecha_creacion)
            VALUES (@Id, @UsuarioId, @Nombre, @ImporteObjetivo, @ImporteAhorrado, @FechaLimite, UTC_TIMESTAMP())";
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Id = id,
            UsuarioId = usuarioId,
            Nombre = nombre,
            ImporteObjetivo = importeObjetivo,
            ImporteAhorrado = importeAhorrado,
            FechaLimite = fechaLimite
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task<bool> ActualizarAsync(Guid usuarioId, Guid id, string nombre, decimal importeObjetivo, decimal importeAhorrado, DateTime? fechaLimite, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();
        const string sql = @"
            UPDATE objetivos_ahorro
            SET nombre = @Nombre, importe_objetivo = @ImporteObjetivo, importe_ahorrado = @ImporteAhorrado, fecha_limite = @FechaLimite
            WHERE id = @Id AND id_usuario = @UsuarioId";
        var afectadas = await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Id = id,
            UsuarioId = usuarioId,
            Nombre = nombre,
            ImporteObjetivo = importeObjetivo,
            ImporteAhorrado = importeAhorrado,
            FechaLimite = fechaLimite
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
