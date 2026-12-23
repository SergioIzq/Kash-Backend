using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Shared.Application.Interfaces;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Infrastructure.Services.Auth;

public sealed class ApiTokenService : IApiTokenService
{
    public const int MaxLongitudNombre = 60;

    private readonly KashDbContext _db;
    private readonly IApiTokenHasher _hasher;

    public ApiTokenService(KashDbContext db, IApiTokenHasher hasher)
    {
        _db = db;
        _hasher = hasher;
    }

    public async Task<IReadOnlyList<ApiTokenResumen>> ListarAsync(Guid usuarioId, CancellationToken ct = default)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var tokens = await _db.ApiTokens.AsNoTracking()
            .Where(t => t.UsuarioId == usuario)
            .OrderByDescending(t => t.FechaCreacion)
            .Select(t => new { t.Id, t.Nombre, t.Permiso, t.FechaCreacion })
            .ToListAsync(ct);

        // MySQL no guarda la zona: se marca como UTC para que el navegador muestre el día correcto.
        return tokens.Select(t => new ApiTokenResumen(t.Id, t.Nombre, t.Permiso, DateTime.SpecifyKind(t.FechaCreacion, DateTimeKind.Utc))).ToList();
    }

    public async Task<Result<ApiTokenCreado>> CrearAsync(Guid usuarioId, string? nombre, string? permiso, CancellationToken ct = default)
    {
        nombre = nombre?.Trim();
        if (string.IsNullOrEmpty(nombre) || nombre.Length > MaxLongitudNombre)
            return Result.Failure<ApiTokenCreado>(Error.Validation($"El nombre del token es obligatorio y admite {MaxLongitudNombre} caracteres como máximo."));
        if (!PermisoApiToken.EsValido(permiso))
            return Result.Failure<ApiTokenCreado>(Error.Validation("El permiso del token no es válido."));

        var (valor, hash) = _hasher.GenerateToken();
        var registro = new ApiTokenRecord
        {
            Id = Guid.NewGuid(),
            UsuarioId = UsuarioId.CreateFromDatabase(usuarioId),
            Nombre = nombre,
            Permiso = permiso!,
            Hash = hash,
            FechaCreacion = DateTime.UtcNow
        };
        _db.ApiTokens.Add(registro);
        await _db.SaveChangesAsync(ct);

        return Result.Success(new ApiTokenCreado(registro.Id, registro.Nombre, registro.Permiso, registro.FechaCreacion, valor));
    }

    public async Task<Result> RevocarAsync(Guid usuarioId, Guid tokenId, CancellationToken ct = default)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var borrados = await _db.ApiTokens.Where(t => t.Id == tokenId && t.UsuarioId == usuario).ExecuteDeleteAsync(ct);
        return borrados == 0 ? Result.Failure(Error.NotFound("Token no encontrado")) : Result.Success();
    }

    public async Task<ApiTokenIdentidad?> IdentificarAsync(string token, CancellationToken ct = default)
    {
        var hash = _hasher.Hash(token);
        var fila = await (
                from t in _db.ApiTokens
                join u in _db.Set<Usuario>() on t.UsuarioId equals u.Id
                where t.Hash == hash
                select new { t.UsuarioId, u.Correo, t.Permiso })
            .AsNoTracking().FirstOrDefaultAsync(ct);

        return fila is null ? null : new ApiTokenIdentidad(fila.UsuarioId.Value, fila.Correo.Value, fila.Permiso);
    }

    public async Task<bool> CatalogoEsDelUsuarioAsync(Guid usuarioId, CatalogoGasto catalogo, CancellationToken ct = default)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var categoria = CategoriaId.CreateFromDatabase(catalogo.CategoriaId);
        var concepto = ConceptoId.CreateFromDatabase(catalogo.ConceptoId);
        var cuenta = CuentaId.CreateFromDatabase(catalogo.CuentaId);
        var formaPago = FormaPagoId.CreateFromDatabase(catalogo.FormaPagoId);

        if (!await _db.Set<Categoria>().AnyAsync(c => c.Id == categoria && c.IdUsuario == usuario, ct)
            || !await _db.Set<Concepto>().AnyAsync(c => c.Id == concepto && c.UsuarioId == usuario, ct)
            || !await _db.Set<Cuenta>().AnyAsync(c => c.Id == cuenta && c.UsuarioId == usuario, ct)
            || !await _db.Set<FormaPago>().AnyAsync(f => f.Id == formaPago && f.UsuarioId == usuario, ct))
            return false;

        if (catalogo.ProveedorId is { } idProveedor)
        {
            var proveedor = ProveedorId.CreateFromDatabase(idProveedor);
            if (!await _db.Set<Proveedor>().AnyAsync(p => p.Id == proveedor && p.UsuarioId == usuario, ct)) return false;
        }

        if (catalogo.PersonaId is { } idPersona)
        {
            var persona = PersonaId.CreateFromDatabase(idPersona);
            if (!await _db.Set<Persona>().AnyAsync(p => p.Id == persona && p.UsuarioId == usuario, ct)) return false;
        }

        return true;
    }
}
