using Kash.Application.Features.Banca;
using Kash.Application.Features.Movimientos.Commands.Import.Models;
using SergioIzq.Domain.Kernel.Abstractions.Results;

namespace Kash.Application.Interfaces;

/// <summary>
/// Conexión bancaria con Enable Banking (solo lectura), usando la aplicación de cada usuario.
/// Todo se filtra por <c>usuarioId</c>: lo que es de otro usuario responde igual que si no existiera (404).
/// </summary>
public interface IBancaService
{
    Task<Result<ConfiguracionBanca>> GetConfiguracionAsync(Guid usuarioId, CancellationToken ct = default);
    Task<Result<ConfiguracionBanca>> GuardarConfiguracionAsync(Guid usuarioId, string applicationId, string clavePrivadaPem, CancellationToken ct = default);
    Task<Result> BorrarConfiguracionAsync(Guid usuarioId, CancellationToken ct = default);

    Task<Result<IReadOnlyList<BancoDisponible>>> GetBancosAsync(Guid usuarioId, string pais, CancellationToken ct = default);
    Task<Result<AutorizacionBanco>> IniciarConexionAsync(Guid usuarioId, string banco, string pais, CancellationToken ct = default);
    Task<Result<ConexionBancaria>> CompletarConexionAsync(Guid usuarioId, string code, string state, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ConexionBancaria>>> GetConexionesAsync(Guid usuarioId, CancellationToken ct = default);
    Task<Result<SincronizacionEstado>> SincronizarAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default);
    Task<Result<SincronizacionEstado>> GetSincronizacionAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default);
    Task EjecutarSincronizacionEnSegundoPlanoAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default);
    Task<Result> BorrarConexionAsync(Guid usuarioId, Guid conexionId, CancellationToken ct = default);
    Task<Result> VincularCuentaAsync(Guid usuarioId, Guid cuentaBancoId, Guid? cuentaKashId, DateTime? importarDesde = null, CancellationToken ct = default);
    Task<Result<IReadOnlyList<MovimientoBancoResumen>>> EmparejarPendientesAsync(Guid usuarioId, CancellationToken ct = default);
    Task<Result> SetAutoAceptarAsync(Guid usuarioId, bool activo, CancellationToken ct = default);
    Task<Result<IReadOnlyList<MovimientoBancoResumen>>> GetAutomaticosAsync(Guid usuarioId, CancellationToken ct = default);
    Task<Result> DeshacerAutomaticoAsync(Guid usuarioId, Guid movimientoBancoId, CancellationToken ct = default);
    /// <summary>El usuario confirma que el pendiente es esa ocurrencia del programado: se cumple y el programado aprende su huella.</summary>
    Task<Result<Guid>> ConfirmarProgramadoAsync(Guid usuarioId, Guid movimientoBancoId, string tipo, Guid programadoId, DateTime fechaPrevista, CancellationToken ct = default);
    /// <summary>El usuario dice que el pendiente no es ningún programado: no se vuelve a sugerir.</summary>
    Task<Result> RechazarProgramadoAsync(Guid usuarioId, Guid movimientoBancoId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<Guid>>> GetConfirmadosAsync(Guid usuarioId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<MovimientoBancoResumen>>> GetSinConfirmarAsync(Guid usuarioId, CancellationToken ct = default);
    /// <summary>Movimientos ya leídos del banco que podrían ser ese gasto o ingreso apuntado a mano.</summary>
    Task<Result<IReadOnlyList<CandidatoBanco>>> GetCandidatosAsync(Guid usuarioId, string tipo, Guid movimientoId, CancellationToken ct = default);
    /// <param name="conservar">Obligatorio si el del banco ya tiene otro en Kash: ver <see cref="ConservarDuplicado"/>. El otro va a la papelera.</param>
    Task<Result> EnlazarAsync(Guid usuarioId, string tipo, Guid movimientoId, Guid movimientoBancoId, string? conservar, CancellationToken ct = default);
    /// <summary>El usuario da por bueno un gasto o ingreso que el banco no confirma: no se vuelve a avisar.</summary>
    Task<Result> VerificarAsync(Guid usuarioId, string tipo, Guid movimientoId, CancellationToken ct = default);
    Task<Result> QuitarVerificacionAsync(Guid usuarioId, Guid movimientoId, CancellationToken ct = default);
    Task<Result> AjustarSaldoAsync(Guid usuarioId, Guid cuentaBancoId, CancellationToken ct = default);
    Task<Result<Guid>> ConfirmarTraspasoAsync(Guid usuarioId, Guid gastoId, Guid ingresoId, CancellationToken ct = default);

    Task<Result<IReadOnlyList<MovimientoBancoPendiente>>> GetPendientesAsync(Guid usuarioId, CancellationToken ct = default);
    /// <param name="aprender">Crear reglas para los comercios que el usuario ya ha clasificado igual varias veces.</param>
    Task<Result<ImportarMovimientosResult>> ConfirmarPendientesAsync(Guid usuarioId, IReadOnlyList<MovimientoBancoConfirmar> items, CancellationToken ct = default, bool aprender = false);
    Task<Result<IReadOnlyList<SugerenciaRegla>>> GetSugerenciasReglasAsync(Guid usuarioId, CancellationToken ct = default);
    /// <summary>Acepta un pendiente sin pareja como traspaso con otra cuenta (no vinculada) del usuario.</summary>
    Task<Result<Guid>> ConfirmarTraspasoUnLadoAsync(Guid usuarioId, Guid movimientoBancoId, Guid cuentaKashId, bool otroLadoIncluido, CancellationToken ct = default);
    /// <summary>Convierte un gasto o ingreso ya creado en un traspaso con otra cuenta del usuario.</summary>
    Task<Result<Guid>> ConvertirEnTraspasoAsync(Guid usuarioId, string tipo, Guid movimientoId, Guid cuentaKashId, bool otroLadoIncluido, CancellationToken ct = default);
    Task<Result<int>> DescartarPendientesAsync(Guid usuarioId, IReadOnlyList<Guid> ids, CancellationToken ct = default);

    /// <summary>Job horario de Hangfire: sincroniza las conexiones vigentes a las que ya les toca (cada 6 horas).</summary>
    Task SincronizarTodasAsync(CancellationToken ct = default);
}
