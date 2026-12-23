using Kash.Application.Features.Movimientos.Commands.Import.Models;

namespace Kash.Application.Features.Banca;

public sealed record ConfiguracionBanca(bool Configurada, string? ApplicationId, string? NombreAplicacion, string UrlRetorno, bool AutoAceptar = false);

public sealed record BancoDisponible(string Nombre, string Pais, string? Logo, int? MaxDiasConsentimiento);

public sealed record AutorizacionBanco(string UrlAutorizacion);

/// <summary>estado: "activa" · "caduca_pronto" (≤ 7 días) · "caducada" · "error" (mensaje en <see cref="Error"/>).</summary>
public sealed record ConexionBancaria(
    Guid Id,
    string Banco,
    DateTime ValidaHasta,
    string Estado,
    DateTime? UltimaSincronizacion,
    string? Error,
    IReadOnlyList<CuentaBancaria> Cuentas,
    /// <summary>Cuándo hará Kash la siguiente lectura automática (UTC); null si no habrá (caducada o sin cuentas vinculadas).</summary>
    DateTime? ProximaSincronizacion = null);

public sealed record CuentaBancaria(
    Guid CuentaBancoId,
    string? Nombre,
    string? IbanEnmascarado,
    string? Moneda,
    decimal? SaldoBanco,
    DateTime? FechaSaldo,
    Guid? CuentaKashId,
    string? CuentaKashNombre,
    decimal? SaldoKash,
    /// <summary>El saldo de Kash ya se fijó con el del banco; si no, una diferencia puede ser historial a revisar.</summary>
    bool SaldoFijado = false);

/// <summary>Resumen de un movimiento para listas (emparejados, creados automáticamente, sin confirmar por el banco).</summary>
public sealed record MovimientoBancoResumen(Guid Id, DateTime Fecha, string Descripcion, decimal Importe, string Tipo, string CuentaNombre);

/// <summary>Movimiento ya leído del banco que podría ser uno apuntado a mano.</summary>
/// <param name="Duplicado">Otro gasto o ingreso de Kash que ya está enlazado con él.</param>
public sealed record CandidatoBanco(Guid Id, DateTime Fecha, string Descripcion, decimal Importe, MovimientoBancoResumen? Duplicado);

/// <summary>Cuál se conserva cuando el movimiento del banco ya tiene otro gasto o ingreso en Kash.</summary>
public static class ConservarDuplicado
{
    /// <summary>El que el usuario apuntó a mano (el del aviso).</summary>
    public const string Apuntado = "apuntado";
    /// <summary>El que ya estaba enlazado con el banco.</summary>
    public const string Existente = "existente";
}

public sealed record SincronizacionEstado(
    string Estado,
    DateTime? IniciadaEn,
    DateTime? FinalizadaEn,
    int? Nuevos,
    string? Error,
    /// <summary>Si el banco agotó su límite diario: hasta cuándo no se puede sincronizar (UTC).</summary>
    DateTime? BloqueadaHasta = null,
    /// <summary>Cuándo hará Kash la siguiente lectura automática (UTC); null si no habrá (caducada o sin cuentas vinculadas).</summary>
    DateTime? ProximaSincronizacion = null);

/// <summary>Los campos de la previsualización del importador más el id del pendiente y el banco.</summary>
public sealed record MovimientoBancoPendiente(
    string Id,
    string Banco,
    DateTime Fecha,
    string Descripcion,
    decimal Importe,
    string Tipo,
    string CuentaNombre,
    string CategoriaNombre,
    string ConceptoNombre,
    string FormaPagoNombre,
    string? ProveedorNombre,
    bool EsDuplicado,
    bool ReglaAplicada,
    string? ReglaPatron,
    string? SugerenciaOrigen,
    /// <summary>Id del pendiente que forma pareja con este (mismo importe, signo contrario, otra cuenta tuya): un traspaso.</summary>
    string? TraspasoConId = null,
    /// <summary>El banco aún no lo ha contabilizado: puede cambiar de importe o desaparecer.</summary>
    bool Provisional = false,
    /// <summary>Texto estable para crear una regla ("MERCADONA"); agrupa la bandeja por comercio.</summary>
    string? PatronSugerido = null,
    /// <summary>Comercio o persona que manda el banco (null si no viene o está enmascarado).</summary>
    string? Contraparte = null,
    /// <summary>Otra cuenta tuya que menciona la descripción: probablemente un traspaso a o desde ella.</summary>
    Guid? TraspasoCuentaId = null,
    string? TraspasoCuentaNombre = null,
    /// <summary>Ocurrencias esperadas de programados que podrían ser este movimiento (encaje dudoso): se pregunta al usuario.</summary>
    IReadOnlyList<ProgramadoCandidato>? ProgramadosCandidatos = null);

/// <summary>Ocurrencia de un programado que podría ser un movimiento del banco («¿Es la luz?»).</summary>
public sealed record ProgramadoCandidato(string Tipo, Guid ProgramadoId, string Nombre, DateTime FechaPrevista, decimal Importe);

/// <summary>Regla que Kash propone porque ese comercio se ha clasificado siempre igual.</summary>
public sealed record SugerenciaRegla(string Patron, string Tipo, string CategoriaNombre, string ConceptoNombre, string? ProveedorNombre, int Veces, string Ejemplo);

/// <summary>Los campos de MovimientoConfirmar del importador más el id del pendiente.</summary>
public sealed record MovimientoBancoConfirmar(
    Guid Id,
    DateTime Fecha,
    string Descripcion,
    decimal Importe,
    string Tipo,
    string CuentaNombre,
    string CategoriaNombre,
    string ConceptoNombre,
    string FormaPagoNombre,
    string? ProveedorNombre)
{
    public MovimientoConfirmarDto ComoConfirmar() => new(
        Fecha, Descripcion, Importe, Tipo, CuentaNombre, CategoriaNombre, ConceptoNombre, FormaPagoNombre, ProveedorNombre);
}
