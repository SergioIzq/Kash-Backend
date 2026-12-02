namespace Kash.Application.Interfaces;

/// <summary>Aplicación de Enable Banking de un usuario: su Application ID (kid del JWT) y su clave privada RSA (PEM).</summary>
public sealed record EnableBankingCredenciales(string ApplicationId, string ClavePrivadaPem);

/// <summary>Banco disponible. <see cref="MaxSegundosConsentimiento"/> es maximum_consent_validity de /aspsps.</summary>
public sealed record AspspInfo(string Nombre, string Pais, string? Logo, long? MaxSegundosConsentimiento);

public sealed record CuentaSesion(string Uid, string? Nombre, string? Iban, string? Moneda);

public sealed record SesionBanco(string SessionId, DateTimeOffset ValidaHasta, string Banco, string Pais, IReadOnlyList<CuentaSesion> Cuentas);

public sealed record SaldoBanco(decimal Importe, DateTimeOffset? Fecha);

/// <summary>
/// Movimiento contabilizado (BOOK). <see cref="Clave"/> es transaction_id, si no entry_reference, si no un hash.
/// <see cref="Importe"/> lleva signo: negativo = gasto.
/// </summary>
/// <summary>Provisional: el banco aún no lo ha contabilizado (PDNG).</summary>
public sealed record TransaccionBanco(string Clave, DateTime Fecha, decimal Importe, string Descripcion, bool Provisional = false, string? Mcc = null);

/// <summary>Error devuelto por Enable Banking. Nunca incluye claves ni tokens.</summary>
public sealed class EnableBankingException(int status, string? codigo, string mensaje) : Exception(mensaje)
{
    private static readonly HashSet<string> CodigosSesionCaducada =
        ["EXPIRED_SESSION", "CLOSED_SESSION", "REVOKED_SESSION", "SESSION_DOES_NOT_EXIST", "WRONG_SESSION_STATUS"];

    public int Status { get; } = status;
    public string? Codigo { get; } = codigo;

    /// <summary>La sesión ya no sirve: el usuario tiene que volver a conectar el banco.</summary>
    public bool SesionCaducada => Codigo is not null && CodigosSesionCaducada.Contains(Codigo);

    /// <summary>
    /// El banco ha agotado los accesos permitidos para el consentimiento (PSD2: unas 4 lecturas al día sin el
    /// usuario presente). Reintentar antes de que se reinicie el contador solo gasta más llamadas.
    /// </summary>
    public bool LimiteExcedido => Codigo == "ASPSP_RATE_LIMIT_EXCEEDED" || Status == 429;
}

/// <summary>
/// Cliente de la API de Enable Banking (solo lectura: nunca se usan los endpoints de pagos).
/// Cada llamada se firma con la aplicación del propio usuario.
/// </summary>
public interface IEnableBankingClient
{
    /// <summary>GET /application: nombre de la aplicación. Sirve para validar las credenciales.</summary>
    Task<string> GetNombreAplicacionAsync(EnableBankingCredenciales credenciales, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AspspInfo>> GetBancosAsync(EnableBankingCredenciales credenciales, string pais, CancellationToken cancellationToken = default);

    /// <summary>POST /auth: devuelve la URL a la que redirigir al usuario para autorizar en su banco.</summary>
    Task<string> IniciarAutorizacionAsync(
        EnableBankingCredenciales credenciales, string banco, string pais, DateTimeOffset validaHasta,
        string urlRetorno, string state, CancellationToken cancellationToken = default);

    /// <summary>POST /sessions con el code que devuelve el banco.</summary>
    Task<SesionBanco> CrearSesionAsync(EnableBankingCredenciales credenciales, string code, CancellationToken cancellationToken = default);

    /// <summary>DELETE /sessions/{id}: revoca el consentimiento.</summary>
    Task CerrarSesionAsync(EnableBankingCredenciales credenciales, string sessionId, CancellationToken cancellationToken = default);

    Task<SaldoBanco?> GetSaldoAsync(EnableBankingCredenciales credenciales, string cuentaUid, CancellationToken cancellationToken = default);

    /// <summary>Movimientos contabilizados desde <paramref name="desde"/> (todas las páginas).</summary>
    Task<IReadOnlyList<TransaccionBanco>> GetMovimientosAsync(
        EnableBankingCredenciales credenciales, string cuentaUid, DateOnly desde, CancellationToken cancellationToken = default);
}
