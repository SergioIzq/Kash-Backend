using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Interfaces;

/// <summary>Permisos de un token de API personal, tal como se guardan y viajan en la API.</summary>
public static class PermisoApiToken
{
    /// <summary>Solo consultas.</summary>
    public const string Lectura = "lectura";

    /// <summary>Consultas y crear gastos, sin dar de alta categorías, cuentas ni otros catálogos.</summary>
    public const string Gastos = "gastos";

    /// <summary>Lo mismo que la sesión del usuario.</summary>
    public const string Total = "total";

    public static bool EsValido(string? permiso) => permiso is Lectura or Gastos or Total;
}

/// <summary>Token de API tal como se lista: nunca incluye su valor.</summary>
public sealed record ApiTokenResumen(Guid Id, string Nombre, string Permiso, DateTime CreadoEn);

/// <summary>Token recién creado. <paramref name="Token"/> es su valor en claro y solo se devuelve aquí.</summary>
public sealed record ApiTokenCreado(Guid Id, string Nombre, string Permiso, DateTime CreadoEn, string Token);

/// <summary>Propietario y permiso de un token activo.</summary>
public sealed record ApiTokenIdentidad(Guid UsuarioId, string Correo, string Permiso);

/// <summary>Elementos de catálogo que referencia un gasto.</summary>
public sealed record CatalogoGasto(Guid CategoriaId, Guid ConceptoId, Guid CuentaId, Guid FormaPagoId, Guid? ProveedorId, Guid? PersonaId);

/// <summary>Tokens de API personales de cada usuario.</summary>
public interface IApiTokenService
{
    Task<IReadOnlyList<ApiTokenResumen>> ListarAsync(Guid usuarioId, CancellationToken ct = default);

    Task<Result<ApiTokenCreado>> CrearAsync(Guid usuarioId, string? nombre, string? permiso, CancellationToken ct = default);

    /// <summary>Revoca un token del usuario. Falla con NotFound si no existe o es de otro usuario.</summary>
    Task<Result> RevocarAsync(Guid usuarioId, Guid tokenId, CancellationToken ct = default);

    /// <summary>Propietario del token en claro recibido, o null si no corresponde a ninguno activo.</summary>
    Task<ApiTokenIdentidad?> IdentificarAsync(string token, CancellationToken ct = default);

    /// <summary>Indica si todos los elementos existen y son del usuario.</summary>
    Task<bool> CatalogoEsDelUsuarioAsync(Guid usuarioId, CatalogoGasto catalogo, CancellationToken ct = default);
}
