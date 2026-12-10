using Kash.Domain.IngresosProgramados.Eventos;
using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kash.Domain;

[Table("ingresos_programados")]
public sealed class IngresoProgramado : AbsEntity<IngresoProgramadoId>
{
    private IngresoProgramado() : base(IngresoProgramadoId.Create(Guid.NewGuid()).Value)
    {
    }
    private IngresoProgramado(
        IngresoProgramadoId id,
        Cantidad importe,
        DateTime fechaEjecucion,
        ConceptoId conceptoId,
        ClienteId? clienteId,
        PersonaId? personaId,
        CuentaId cuentaId,
        FormaPagoId formaPagoId,
        Frecuencia frecuencia,
        string hangfireJobId,
        UsuarioId usuarioId,
        Descripcion? descripcion = null) : base(id)
    {
        Importe = importe;
        FechaEjecucion = fechaEjecucion;

        ConceptoId = conceptoId;
        ClienteId = clienteId;
        PersonaId = personaId;
        CuentaId = cuentaId;
        FormaPagoId = formaPagoId;

        Frecuencia = frecuencia;
        Descripcion = descripcion;
        Activo = true;
        HangfireJobId = hangfireJobId;
        UsuarioId = usuarioId;
    }

    public Cantidad Importe { get; private set; }
    public Frecuencia Frecuencia { get; private set; }
    public Descripcion? Descripcion { get; private set; }
    public DateTime FechaEjecucion { get; private set; }
    public bool Activo { get; private set; }
    public ConceptoId ConceptoId { get; private set; }
    public ClienteId? ClienteId { get; private set; }
    public PersonaId? PersonaId { get; private set; }
    public CuentaId CuentaId { get; private set; }
    public UsuarioId UsuarioId { get; private set; }
    public FormaPagoId FormaPagoId { get; private set; }
    public string HangfireJobId { get; private set; } = string.Empty;

    /// <summary>En una cuenta vinculada al banco, el cargo real puede ser otro (luz, agua…): encaja dentro del margen.</summary>
    public bool ImporteVariable { get; private set; }
    /// <summary>Diferencia máxima en % con el importe previsto cuando <see cref="ImporteVariable"/>; null si no lo es.</summary>
    public decimal? MargenImporte { get; private set; }
    /// <summary>Contraparte con la que el banco describe este programado; la aprende el primer encaje.</summary>
    public string? Huella { get; private set; }

    /// <summary>Activa o desactiva el importe variable y su margen (1–100 %, 20 si no se indica).</summary>
    public Result ConfigurarImporte(bool importeVariable, decimal? margen)
    {
        var resultado = ImporteProgramado.Margen(importeVariable, margen);
        if (resultado.IsFailure) return Result.Failure(resultado.Error);
        ImporteVariable = importeVariable;
        MargenImporte = resultado.Value;
        return Result.Success();
    }

    /// <summary>Guarda cómo describe el banco este programado (contraparte ya normalizada).</summary>
    public void AprenderHuella(string? huella) => Huella = string.IsNullOrWhiteSpace(huella) ? null : huella.Trim();

    /// <summary>
    /// Cuenta remunerada: % de interés anual (TAE). Si tiene valor, cada ejecución crea un ingreso
    /// calculado sobre el saldo de la cuenta en ese momento en lugar de usar <see cref="Importe"/>.
    /// </summary>
    public decimal? InteresAnual { get; private set; }

    public Result EstablecerInteresAnual(decimal? interesAnual)
    {
        if (interesAnual is <= 0 or > 100)
            return Result.Failure(Error.Validation("El interés anual debe estar entre 0 y 100 %."));
        InteresAnual = interesAnual;
        return Result.Success();
    }

    /// <summary>Interés de un periodo de la frecuencia sobre el saldo dado, redondeado a céntimos. 0 si el saldo no es positivo.</summary>
    public static decimal CalcularInteres(decimal saldo, decimal interesAnual, string frecuencia)
    {
        if (saldo <= 0) return 0;
        var periodosAlAnio = frecuencia.ToUpperInvariant() switch
        {
            "DIARIO" => 365m,
            "SEMANAL" => 52m,
            "ANUAL" => 1m,
            _ => 12m // Mensual
        };
        return Math.Round(saldo * interesAnual / 100m / periodosAlAnio, 2, MidpointRounding.AwayFromZero);
    }

    public static IngresoProgramado Create(
        Cantidad importe,
        DateTime fechaEjecucion,
        ConceptoId conceptoId,
        ClienteId? clienteId,
        Frecuencia frecuencia,
        PersonaId? personaId,
        CuentaId cuentaId,
        FormaPagoId formaPagoId,
        string hangfireJobId,
        UsuarioId usuarioId,
        Descripcion? descripcion = null)
    {
        var ingresoProgram = new IngresoProgramado(
            IngresoProgramadoId.Create(Guid.NewGuid()).Value,
            importe,
            fechaEjecucion,
            conceptoId,
            clienteId,
            personaId,
            cuentaId,
            formaPagoId,
            frecuencia,
            hangfireJobId,
            usuarioId,
            descripcion);

        // LANZAR EVENTO DE DOMINIO
        ingresoProgram.AddDomainEvent(new IngresoProgramadoCreadoEvent(
            ingresoProgram.Id.Value,
            frecuencia,
            fechaEjecucion
        ));

        return ingresoProgram;
    }

    /// <summary>
    /// Cambia los detalles de la programación.
    /// </summary>
    public Result Reprogramar(DateTime nuevaFecha, Frecuencia nuevaFrecuencia)
    {
        // Aplica reglas de negocio aquí (ej: la nueva fecha debe ser futura)
        if (nuevaFecha < DateTime.Today)
        {
            return Result.Failure(Error.Validation("La reprogramación debe ser para una fecha futura."));
        }
        FechaEjecucion = nuevaFecha;
        Frecuencia = nuevaFrecuencia;

        return Result.Success();
    }

    /// <summary>
    /// Actualiza todos los datos del ingreso programado.
    /// </summary>
    public Result Update(
        Cantidad importe,
        DateTime fechaEjecucion,
        ConceptoId conceptoId,
        ClienteId? clienteId,
        PersonaId? personaId,
        CuentaId cuentaId,
        FormaPagoId formaPagoId,
        Frecuencia frecuencia,
        bool activo,
        Descripcion? descripcion = null)
    {
        // Solo si se cambia: la fecha guardada es el inicio de la recurrencia y, tras la primera
        // ejecución, siempre queda en el pasado. Exigirla futura bloqueaba cualquier edición.
        if (fechaEjecucion < DateTime.Today && fechaEjecucion.Date != FechaEjecucion.Date)
        {
            return Result.Failure(Error.Validation("La fecha de ejecución debe ser futura."));
        }

        Importe = importe;
        FechaEjecucion = fechaEjecucion;
        ConceptoId = conceptoId;
        ClienteId = clienteId;
        PersonaId = personaId;
        CuentaId = cuentaId;
        FormaPagoId = formaPagoId;
        Frecuencia = frecuencia;
        Activo = activo;
        Descripcion = descripcion;

        return Result.Success();
    }

    /// <summary>
    /// Marca el Ingreso como inactivo.
    /// </summary>
    public void Desactivar()
    {
        // Aplica reglas de negocio aquí (ej: solo si no está ya ejecutado)
        Activo = false;
        // Opcional: Levantar un evento de dominio
    }

    /// <summary>
    /// Activa el ingreso programado.
    /// </summary>
    public void Activar()
    {
        Activo = true;
    }

    /// <summary>
    /// Marca el ingreso programado como eliminado y lanza el evento de dominio.
    /// Dispara IngresoProgramadoEliminadoEvent.
    /// </summary>
    public void MarkAsDeleted()
    {
        // Lanzar evento de dominio cuando se elimina
        AddDomainEvent(new IngresoProgramadoEliminadoEvent(
            Id,
            HangfireJobId,
            CuentaId,
            Importe));
    }
}
