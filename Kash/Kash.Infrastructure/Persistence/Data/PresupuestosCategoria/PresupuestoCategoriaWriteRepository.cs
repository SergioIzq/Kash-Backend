using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using SergioIzq.Infrastructure.Kernel.Persistence;
using Kash.Shared.Domain.ValueObjects.Ids;

namespace Kash.Infrastructure.Persistence.Data.PresupuestosCategoria
{
    public class PresupuestoCategoriaWriteRepository
        : AbsWriteRepository<PresupuestoCategoria, PresupuestoCategoriaId>, IPresupuestoCategoriaWriteRepository
    {
        public PresupuestoCategoriaWriteRepository(KashDbContext context) : base(context)
        {
        }
    }
}
