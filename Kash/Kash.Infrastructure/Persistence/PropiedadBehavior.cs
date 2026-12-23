using System.Reflection;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Domain.ValueObjects.Ids;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Commands;
using SergioIzq.Application.Kernel.Messaging.Abstracts.Queries;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Infrastructure.Persistence;

/// <summary>
/// Propiedad entre usuarios, en un único punto: lo que se lee, modifica o borra por id y toda referencia a otra
/// entidad debe ser del usuario. Va antes del handler y, por tanto, de la caché "{Entidad}:{id}", que no distingue usuario.
/// Las referencias se reconocen por el nombre de la propiedad; PropiedadTests avisa si aparece una sin comprobar.
/// </summary>
public sealed class PropiedadBehavior<TRequest, TResponse>(KashDbContext db, IUserContext sesion) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    // Se calcula una vez por tipo de petición.
    private static readonly PropertyInfo? Dueño = typeof(TRequest).GetProperty("UsuarioId");
    private static readonly (PropertyInfo Propiedad, Type Entidad)[] Comprobar = [.. Propiedad.PorComprobar(typeof(TRequest))];

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var indicado = Dueño?.GetValue(request) is Guid g && g != Guid.Empty ? g : (Guid?)null;

        // Con sesión manda la sesión; sin ella (Hangfire), el dueño que trae el comando.
        if ((sesion.UserId ?? indicado) is not { } usuario) return await next(cancellationToken);
        if (indicado is not null && indicado != usuario) return Fallo(Error.NotFound("Recurso no encontrado."));

        foreach (var (propiedad, entidad) in Comprobar)
        {
            // Guid.Empty es «sin id»: así llegan las referencias que se indican solo por nombre.
            if (propiedad.GetValue(request) is Guid id && id != Guid.Empty && !await Propiedad.EsDe(db, entidad, id, usuario, cancellationToken))
                return Fallo(Error.NotFound($"No se encontró {entidad.Name} con ID '{id}'.")); // mismo texto si no existe o es de otro
        }

        return await next(cancellationToken);
    }

    private static TResponse Fallo(Error error) => typeof(TResponse) == typeof(Result)
        ? (TResponse)(object)Result.Failure(error)
        : (TResponse)typeof(Result).GetMethods().Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethod)
            .MakeGenericMethod(typeof(TResponse).GetGenericArguments()[0]).Invoke(null, [error])!;
}

/// <summary>Qué propiedades de una petición apuntan a datos de un usuario y de quién es cada fila.</summary>
public static class Propiedad
{
    private static readonly Dictionary<string, Type> Referencias = new()
    {
        ["CategoriaId"] = typeof(Categoria),
        ["ConceptoId"] = typeof(Concepto),
        ["ProveedorId"] = typeof(Proveedor),
        ["ClienteId"] = typeof(Cliente),
        ["PersonaId"] = typeof(Persona),
        ["FormaPagoId"] = typeof(FormaPago),
        ["CuentaId"] = typeof(Cuenta),
        ["CuentaOrigenId"] = typeof(Cuenta),
        ["CuentaDestinoId"] = typeof(Cuenta),
    };

    private static readonly Type[] PeticionesPorId = [typeof(AbsGetByIdQuery<,,>), typeof(AbsUpdateCommand<,,>), typeof(AbsDeleteCommand<,>)];

    public static IEnumerable<(PropertyInfo Propiedad, Type Entidad)> PorComprobar(Type peticion)
    {
        for (var t = peticion.BaseType; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && PeticionesPorId.Contains(t.GetGenericTypeDefinition()))
                yield return (t.GetProperty("Id")!, t.GetGenericArguments()[0]);
        }

        foreach (var p in peticion.GetProperties())
        {
            if (Referencias.TryGetValue(p.Name, out var entidad) && (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) == typeof(Guid))
                yield return (p, entidad);
        }
    }

    public static Task<bool> EsDe(KashDbContext db, Type entidad, Guid id, Guid usuario, CancellationToken ct)
    {
        var tipoId = entidad.GetProperty("Id")!.PropertyType;
        return (Task<bool>)typeof(Propiedad).GetMethod(nameof(Existe), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(entidad, tipoId)
            .Invoke(null, [db, tipoId.GetMethod("CreateFromDatabase")!.Invoke(null, [id]), UsuarioId.CreateFromDatabase(usuario), ct])!;
    }

    private static Task<bool> Existe<TEntidad, TId>(KashDbContext db, TId id, UsuarioId usuario, CancellationToken ct) where TEntidad : class
    {
        var dueño = typeof(TEntidad).GetProperty("UsuarioId") is null ? "IdUsuario" : "UsuarioId"; // el nombre varía según la entidad
        return db.Set<TEntidad>().AsNoTracking()
            .AnyAsync(e => EF.Property<TId>(e, "Id")!.Equals(id) && EF.Property<UsuarioId>(e, dueño).Equals(usuario), ct);
    }
}
