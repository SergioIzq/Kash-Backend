using Dapper;
using Kash.Shared.Application.Dtos;
using SergioIzq.Infrastructure.Kernel.Persistence;
using ApplicationInterface = Kash.Application.Interfaces;

namespace Kash.Infrastructure.Persistence.Query;

public sealed class PresupuestoCategoriaRepository : ApplicationInterface.IPresupuestoCategoriaRepository
{
    private readonly IDbConnectionFactory _dbConnectionFactory;

    public PresupuestoCategoriaRepository(IDbConnectionFactory dbConnectionFactory)
    {
        _dbConnectionFactory = dbConnectionFactory;
    }

    public async Task<IReadOnlyList<PresupuestoCategoriaListadoDto>> GetByUsuarioAsync(Guid usuarioId, CancellationToken cancellationToken = default)
    {
        using var connection = _dbConnectionFactory.CreateConnection();

        const string sql = @"
            SELECT
                p.id AS Id,
                p.id_categoria AS CategoriaId,
                COALESCE(cat.nombre, '') AS CategoriaNombre,
                p.importe_mensual AS ImporteMensual
            FROM presupuestos_categoria p
            LEFT JOIN categorias cat ON p.id_categoria = cat.id
            WHERE p.id_usuario = @UsuarioId
            ORDER BY cat.nombre";

        var resultados = await connection.QueryAsync<PresupuestoCategoriaListadoDto>(
            new CommandDefinition(sql, new { UsuarioId = usuarioId }, cancellationToken: cancellationToken));

        return resultados.ToList();
    }
}
