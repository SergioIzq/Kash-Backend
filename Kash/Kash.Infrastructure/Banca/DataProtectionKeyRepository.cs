using System.Xml.Linq;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kash.Infrastructure.Banca;

/// <summary>
/// Guarda el anillo de claves de Data Protection en MySQL: dentro del contenedor se perdería en cada despliegue
/// y ya no se podrían descifrar las claves privadas de Enable Banking guardadas.
/// ponytail: las claves van sin cifrar en la BD (quien tenga la BD puede descifrar). Para separarlas, añadir
/// ProtectKeysWithCertificate con un certificado montado fuera de la BD.
/// </summary>
internal sealed class DataProtectionKeyRepository(IServiceScopeFactory scopes) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        return db.DataProtectionKeys.AsNoTracking().Select(k => k.Xml).AsEnumerable().Select(XElement.Parse).ToList();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KashDbContext>();
        db.DataProtectionKeys.Add(new DataProtectionKeyRecord
        {
            FriendlyName = friendlyName,
            Xml = element.ToString(SaveOptions.DisableFormatting)
        });
        db.SaveChanges();
    }
}
