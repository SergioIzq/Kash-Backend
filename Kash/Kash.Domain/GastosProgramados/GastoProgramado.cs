using Kash.Domain.GastosProgramados.Eventos;
using SergioIzq.Domain.Kernel.Abstractions;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kash.Domain;

[Table("gastos_programados")]
public sealed class GastoProgramado : AbsEntity<GastoProgramadoId>
{
    private GastoProgramado() : base(GastoProgramadoId.Create(Guid.NewGuid()).Value)
    {
    }

    private GastoProgramado(
        GastoProgramadoId id,
        Cantidad importe,
        DateTime fechaEjecucion,
        ConceptoId conceptoId,
        ProveedorId? proveedorId,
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
        ProveedorId = proveedorId;
        PersonaId = personaId;
        CuentaId = cuentaId;
        FormaPagoId = formaPagoId;
        UsuarioId = usuarioId;
        Frecuencia = frecuencia;
        Descripcion = descripcion;
        Activo = true;
        HangfireJobId = hangfireJobId;
    }

    public Cantidad Importe { get; private set; }
    public Frecuencia Frecuencia { get; private set; }
    public Descripcion? Descripcion { get; private set; }
    public DateTime FechaEjecucion { get; private set; }
    public bool Activo { get; private set; }
    public ConceptoId ConceptoId { get; private set; }
    public ProveedorId? ProveedorId { get; private set; }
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

    public static GastoProgramado Create(
        Cantidad importe,
        DateTime fechaEjecucion,
        ConceptoId conceptoId,
        ProveedorId? proveedorId,
        Frecuencia frecuencia,
        PersonaId? personaId,
        CuentaId cuentaId,
        FormaPagoId formaPagoId,
        UsuarioId usuarioId,
        string hangfireJobId,

        Descripcion? descripcion = null)
    {
        var gasto = new GastoProgramado(
            GastoProgramadoId.Create(Guid.NewGuid()).Value,
            importe,
            fechaEjecucion,
            conceptoId,
            proveedorId,
            personaId,
            cuentaId,
            formaPagoId,
            frecuencia,
            hangfireJobId,
            usuarioId,
            descripcion);

        // LANZAR EVENTO DE DOMINIO
        gasto.AddDomainEvent(new GastoProgramadoCreadoEvent(
            gasto.Id.Value,
            frecuencia,
            fechaEjecucion
        ));

        return gasto;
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
    /// Actualiza todos los datos del gasto programado.
    /// </summary>
    public Result Update(
        Cantidad importe,
        DateTime fechaEjecucion,
        ConceptoId conceptoId,
        ProveedorId? proveedorId,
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
        ProveedorId = proveedorId;
        PersonaId = personaId;
        CuentaId = cuentaId;
        FormaPagoId = formaPagoId;
        Frecuencia = frecuencia;
        Activo = activo;
        Descripcion = descripcion;

        return Result.Success();
    }

    /// <summary>
    /// Marca el Gasto como inactivo.
    /// </summary>
    public void Desactivar()
    {
        // Aplica reglas de negocio aquí (ej: solo si no está ya ejecutado)
        Activo = false;
        // Opcional: Levantar un evento de dominio
    }

    /// <summary>
    /// Activa el gasto programado.
    /// </summary>
    public void Activar()
    {
        Activo = true;
    }

    /// <summary>
    /// Marca el gasto programado como eliminado y lanza el evento de dominio.
    /// Dispara GastoProgramadoEliminadoEvent.
    /// </summary>
    public void MarkAsDeleted()
    {
        // Lanzar evento de dominio cuando se elimina
        AddDomainEvent(new GastoProgramadoEliminadoEvent(
            HangfireJobId,
            Id,
            CuentaId,
            Importe));
    }
}
