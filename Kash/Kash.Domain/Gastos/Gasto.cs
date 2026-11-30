using Kash.Domain.Gastos.Eventos;
using SergioIzq.Domain.Kernel.Abstractions;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kash.Domain;

[Table("gastos")]
public sealed class Gasto : AbsEntity<GastoId>, IMovimientoEliminable
{
    // Constructor privado sin parámetros para EF Core
    private Gasto() : base(GastoId.Create(Guid.NewGuid()).Value)
    {
    }

    private Gasto(
     GastoId id,
   Cantidad importe,
FechaRegistro fecha,
        ConceptoId conceptoId,
     ProveedorId? proveedorId,
    PersonaId? personaId,
    CuentaId cuentaId,
 FormaPagoId formaPagoId,
        UsuarioId usuarioId,
  Descripcion? descripcion) : base(id)
    {
        Importe = importe;
        Fecha = fecha;
        ConceptoId = conceptoId;
        ProveedorId = proveedorId;
        PersonaId = personaId;
        CuentaId = cuentaId;
        FormaPagoId = formaPagoId;
        UsuarioId = usuarioId;
        Descripcion = descripcion;
    }

    // --- Propiedades Puras del Dominio ---
    public Cantidad Importe { get; private set; }
    public FechaRegistro Fecha { get; private set; }
    public Descripcion? Descripcion { get; private set; }

    // --- IDs (Referencias a otros Agregados) ---
    public ConceptoId ConceptoId { get; private set; }
    public ProveedorId? ProveedorId { get; private set; }
    public PersonaId? PersonaId { get; private set; }
    public CuentaId CuentaId { get; private set; }
    public FormaPagoId FormaPagoId { get; private set; }
    public UsuarioId UsuarioId { get; private set; }

    // --- Detalles de Infraestructura (Solo para Proyecciones/Queries) ---
    public Concepto Concepto { get; private set; } = null!;
    public Proveedor? Proveedor { get; private set; } = null!;
    public Persona? Persona { get; private set; } = null!;
    public Cuenta Cuenta { get; private set; } = null!;
    public FormaPago FormaPago { get; private set; } = null!;
    public Usuario Usuario { get; private set; } = null!;

    // El método Factory (Create) sigue siendo PURO.
    public static Gasto Create(
        Cantidad importe,
        FechaRegistro fecha,
        ConceptoId conceptoId,
        ProveedorId? proveedorId,
        PersonaId? personaId,
        CuentaId cuentaId,
        FormaPagoId formaPagoId,
        UsuarioId usuarioId,
        Descripcion? descripcion)
    {
        var gasto = new Gasto(
            GastoId.Create(Guid.NewGuid()).Value,
                importe,
                fecha,
                conceptoId,
                proveedorId,
                personaId,
                cuentaId,
                formaPagoId,
                usuarioId,
                descripcion
         );

        // Lanzar evento de dominio cuando se crea un gasto
        gasto.AddDomainEvent(new GastoCreadoEvent(gasto.Id, cuentaId, importe));

        return gasto;
    }

    public void Update(
        Cantidad importe,
        FechaRegistro fecha,
        ConceptoId conceptoId,
        ProveedorId? proveedorId,
        PersonaId? personaId,
        CuentaId cuentaId,
        FormaPagoId formaPagoId,
        UsuarioId usuarioId,
        Descripcion? descripcion)
    {
        // Guardar valores anteriores para el evento
        var cuentaIdAnterior = CuentaId;
        var importeAnterior = Importe;

        Importe = importe;
        Fecha = fecha;
        ConceptoId = conceptoId;
        ProveedorId = proveedorId;
        PersonaId = personaId;
        CuentaId = cuentaId;
        FormaPagoId = formaPagoId;
        UsuarioId = usuarioId;
        Descripcion = descripcion;

        // Lanzar evento solo si cambió la cuenta o el importe
        if (!cuentaIdAnterior.Equals(cuentaId) || !importeAnterior.Equals(importe))
        {
            AddDomainEvent(new GastoActualizadoEvent(
                Id,
                cuentaIdAnterior,
                importeAnterior,
                cuentaId,
                importe));
        }
    }

    /// <summary>Fecha UTC del borrado lógico; null si el gasto está activo.</summary>
    public DateTime? DeletedAt { get; private set; }

    /// <summary>
    /// Deshace el borrado lógico y vuelve a aplicar el gasto al saldo de la cuenta
    /// (mismo evento que el alta, así el saldo se recalcula con la lógica de siempre).
    /// </summary>
    public void Restaurar()
    {
        DeletedAt = null;
        AddDomainEvent(new GastoCreadoEvent(Id, CuentaId, Importe));
    }

    /// <summary>
    /// Marca el gasto como eliminado y lanza el evento de dominio.
    /// </summary>
    public void MarkAsDeleted()
    {
        // Lanzar evento de dominio cuando se elimina un gasto
        AddDomainEvent(new GastoEliminadoEvent(Id, CuentaId, Importe));
    }
}
