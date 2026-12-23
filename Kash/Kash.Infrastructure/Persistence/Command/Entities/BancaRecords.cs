namespace Kash.Infrastructure.Persistence.Command.Entities;

/// <summary>Aplicación de Enable Banking del usuario. La clave privada va cifrada con Data Protection.</summary>
public sealed class BancaConfiguracionRecord
{
    public Guid UsuarioId { get; set; }
    public string ApplicationId { get; set; } = null!;
    public string? NombreAplicacion { get; set; }
    public string ClavePrivadaCifrada { get; set; } = null!;
    public DateTime FechaActualizacion { get; set; }
    /// <summary>Crear solos los movimientos claros (encajan con una regla, sin duplicado ni traspaso) al sincronizar.</summary>
    public bool AutoAceptar { get; set; }
}

/// <summary>state de un POST /auth en curso (protección CSRF): caduca a los 15 minutos.</summary>
public sealed class BancaAutorizacionRecord
{
    public string State { get; set; } = null!;
    public Guid UsuarioId { get; set; }
    public string Banco { get; set; } = null!;
    public string Pais { get; set; } = null!;
    public DateTime ExpiraEn { get; set; }
}

public sealed class BancaConexionRecord
{
    public const string EstadoSincronizacionInactiva = "inactiva";
    public const string EstadoSincronizacionPendiente = "pendiente";
    public const string EstadoSincronizacionEnCurso = "en_curso";
    public const string EstadoSincronizacionCompletada = "completada";
    public const string EstadoSincronizacionFallida = "fallida";

    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    public string SessionId { get; set; } = null!;
    public string Banco { get; set; } = null!;
    public string Pais { get; set; } = null!;
    public DateTime ValidaHasta { get; set; }
    public DateTime? UltimaSincronizacion { get; set; }
    public string EstadoSincronizacion { get; set; } = EstadoSincronizacionInactiva;
    public DateTime? SincronizacionIniciadaEn { get; set; }
    public DateTime? SincronizacionFinalizadaEn { get; set; }
    public int? SincronizacionNuevos { get; set; }
    /// <summary>El banco devolvió su límite diario de accesos: no se le vuelve a llamar hasta esta fecha (UTC).</summary>
    public DateTime? SincronizacionBloqueadaHasta { get; set; }
    /// <summary>Último error del banco o de la sincronización (sin datos personales).</summary>
    public string? Error { get; set; }
    /// <summary>Enable Banking ha dicho que la sesión ya no vale (caducada, revocada o cerrada).</summary>
    public bool Caducada { get; set; }

    public List<BancaCuentaRecord> Cuentas { get; set; } = [];
}

public sealed class BancaCuentaRecord
{
    public Guid Id { get; set; }
    public Guid ConexionId { get; set; }
    public Guid UsuarioId { get; set; }
    /// <summary>uid de la cuenta en la sesión de Enable Banking.</summary>
    public string AccountUid { get; set; } = null!;
    public string? Nombre { get; set; }
    public string? IbanEnmascarado { get; set; }
    public string? Moneda { get; set; }
    public decimal? SaldoBanco { get; set; }
    public DateTime? FechaSaldo { get; set; }
    /// <summary>Cuenta de Kash vinculada; solo los movimientos de cuentas vinculadas pasan a la bandeja.</summary>
    public Guid? CuentaKashId { get; set; }
    /// <summary>
    /// Fecha del saldo del banco con el que se fijó el saldo de la cuenta de Kash (null = aún no se ha fijado:
    /// se fija en la siguiente lectura). Los movimientos con fecha hasta ese día ya están dentro de ese saldo.
    /// </summary>
    public DateTime? SaldoFijadoEn { get; set; }
    /// <summary>Los movimientos anteriores a esta fecha no pasan a la bandeja (null = los últimos 90 días).</summary>
    public DateTime? ImportarDesde { get; set; }
    /// <summary>Última lectura de movimientos de esta cuenta (null = nunca: se leen los últimos 90 días).</summary>
    public DateTime? UltimaLectura { get; set; }
}

/// <summary>
/// Movimiento leído del banco. Se guarda tal cual (sin clasificar): la propuesta de categoría y los duplicados
/// se calculan al pedir la bandeja, con las reglas y el historial de ese momento. Las filas aceptadas o
/// descartadas se conservan para no volver a crear el mismo pendiente.
/// </summary>
public sealed class BancaMovimientoRecord
{
    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    public Guid CuentaBancoId { get; set; }
    /// <summary>transaction_id, si no entry_reference, si no un hash de fecha + importe + texto + cuenta.</summary>
    public string ClaveExterna { get; set; } = null!;
    public DateTime Fecha { get; set; }
    public string Descripcion { get; set; } = null!;
    /// <summary>Siempre positivo; el signo está en <see cref="EsGasto"/>.</summary>
    public decimal Importe { get; set; }
    public bool EsGasto { get; set; }
    /// <summary>"pendiente" · "aceptado" · "descartado".</summary>
    public string Estado { get; set; } = EstadoPendiente;
    public DateTime FechaLectura { get; set; }
    /// <summary>Gasto, ingreso o traspaso de Kash que corresponde a este movimiento (creado desde él o ya registrado).</summary>
    public Guid? MovimientoKashId { get; set; }
    /// <summary>Lo creó la aceptación automática (se enseña aparte y se puede deshacer).</summary>
    public bool AceptadoAuto { get; set; }
    /// <summary>El usuario deshizo su aceptación automática: ya no se acepta solo.</summary>
    public bool SinAuto { get; set; }
    /// <summary>El banco aún no lo ha contabilizado (PDNG): puede cambiar o desaparecer.</summary>
    public bool Provisional { get; set; }
    /// <summary>Código de comercio (MCC) si el banco lo manda: propone categoría para comercios nuevos.</summary>
    public string? Mcc { get; set; }
    /// <summary>Cómo lo clasificó el usuario (al aceptarlo, o el movimiento de Kash con el que se emparejó): de aquí salen las reglas.</summary>
    public string? CategoriaNombre { get; set; }
    public string? ConceptoNombre { get; set; }
    /// <summary>El usuario rechazó la sugerencia de programado: no se vuelve a sugerir y sigue el flujo normal.</summary>
    public bool SinEncaje { get; set; }

    public const string EstadoPendiente = "pendiente";
    /// <summary>Ya estaba registrado en Kash (mismo importe y tipo, ±3 días): no se crea de nuevo.</summary>
    public const string EstadoEmparejado = "emparejado";
    public const string EstadoAceptado = "aceptado";
    public const string EstadoDescartado = "descartado";
}

/// <summary>Gasto o ingreso que el usuario da por bueno aunque el banco no lo confirme: no se vuelve a avisar de él.</summary>
public sealed class BancaVerificadoRecord
{
    public Guid MovimientoKashId { get; set; }
    public Guid UsuarioId { get; set; }
    public DateTime Fecha { get; set; }
}

/// <summary>Claves de ASP.NET Core Data Protection en la BD, para que sobrevivan a los despliegues de Docker.</summary>
public sealed class DataProtectionKeyRecord
{
    public int Id { get; set; }
    public string? FriendlyName { get; set; }
    public string Xml { get; set; } = null!;
}
