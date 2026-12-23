using Kash.Domain;
using Kash.Domain.Errors;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using SergioIzq.Infrastructure.Kernel.Persistence;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;

namespace Kash.Infrastructure.Persistence.Data.Cuentas
{
    public class CuentaWriteRepository : AbsWriteRepository<Cuenta, CuentaId>, ICuentaWriteRepository
    {
        private readonly ICuentaReadRepository _readRepository;

        public CuentaWriteRepository(
            KashDbContext context,
            ICuentaReadRepository readRepository) : base(context)
        {
            _readRepository = readRepository;
        }

        /// <summary>
        /// Con tracking de verdad: el constructor base deja el contexto en NoTracking y FindAsync entonces devuelve la
        /// cuenta suelta; el Update posterior la adjunta con original = actual y el token de concurrencia del saldo
        /// no protegería nada. AsTracking además reutiliza la instancia si ya está en el contexto.
        /// </summary>
        public override async Task<Cuenta?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var cuentaId = CuentaId.CreateFromDatabase(id);
            return await _context.Set<Cuenta>().AsTracking().FirstOrDefaultAsync(c => c.Id == cuentaId, cancellationToken);
        }

        public async Task<Result<Cuenta>> FindOrCreateAsync(Cuenta entity, CancellationToken cancellationToken = default)
        {
            var nombreBuscado = entity.Nombre.Value;

            var usuarioIdObj = entity.UsuarioId;

            var cuentasDelUsuario = await _context.Set<Cuenta>()
                .Where(fp => fp.UsuarioId == usuarioIdObj)
                .ToListAsync(cancellationToken);

            var existingCuenta = cuentasDelUsuario
                .FirstOrDefault(fp => fp.Nombre.Value.Equals(nombreBuscado, StringComparison.OrdinalIgnoreCase));

            if (existingCuenta != null)
            {
                return Result.Success(existingCuenta);
            }

            await base.CreateAsync(entity, cancellationToken);

            return Result.Success(entity);
        }

        public async Task<Result> CreateAsyncWithValidation(Cuenta entity, CancellationToken cancellationToken = default)
        {
            // 1. Validar duplicados
            var exists = await _readRepository.ExistsWithSameNameAsync(
                entity.Nombre,
                entity.UsuarioId,
                cancellationToken);

            if (exists)
            {
                return Result.Failure(CuentaErrors.NombreDuplicado(entity.Nombre.Value));
            }

            // 2. Agregar al contexto
            await base.CreateAsync(entity, cancellationToken);

            return Result.Success();
        }

        public async Task<Result> UpdateAsync(Cuenta entity, CancellationToken cancellationToken = default)
        {
            // 1. Validar duplicados (excepto la propia entidad)
            var exists = await _readRepository.ExistsWithSameNameExceptAsync(
                entity.Nombre,
                entity.UsuarioId,
                entity.Id.Value,
                cancellationToken);

            if (exists)
            {
                return Result.Failure(CuentaErrors.NombreDuplicado(entity.Nombre.Value));
            }

            // 2. Marcar como modificado
            base.Update(entity);

            return Result.Success();
        }

        public async Task<Result> ComprobarSinUsoAsync(CuentaId id, CancellationToken cancellationToken = default)
        {
            // El filtro global de los movimientos ya deja fuera los de la papelera.
            if (await _context.Set<Gasto>().AnyAsync(g => g.CuentaId == id, cancellationToken)
                || await _context.Set<Ingreso>().AnyAsync(i => i.CuentaId == id, cancellationToken)
                || await _context.Set<Traspaso>().AnyAsync(t => t.CuentaOrigenId == id || t.CuentaDestinoId == id, cancellationToken))
                return Result.Failure(CuentaErrors.ConMovimientos);

            if (await _context.Set<GastoProgramado>().AnyAsync(g => g.CuentaId == id, cancellationToken)
                || await _context.Set<IngresoProgramado>().AnyAsync(i => i.CuentaId == id, cancellationToken)
                || await _context.Set<TraspasoProgramado>().AnyAsync(t => t.CuentaOrigenId == id || t.CuentaDestinoId == id, cancellationToken))
                return Result.Failure(CuentaErrors.ConProgramados);

            var cuentaId = id.Value;
            if (await _context.Set<BancaCuentaRecord>().AnyAsync(b => b.CuentaKashId == cuentaId, cancellationToken))
                return Result.Failure(CuentaErrors.VinculadaAlBanco);

            return Result.Success();
        }
    }
}
