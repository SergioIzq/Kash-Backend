using Kash.Domain;
using Kash.Shared.Domain.ValueObjects;
using Kash.Shared.Domain.ValueObjects.Ids;
using Xunit;

namespace Kash.Tests;

/// <summary>
/// La fecha de ejecución de un programado es el inicio de su recurrencia: tras la primera ejecución queda
/// en el pasado. Editar cualquier otro campo no debe fallar por ello; cambiarla a una fecha pasada, sí.
/// </summary>
public class ProgramadosEdicionTests
{
    private static readonly DateTime Pasada = DateTime.Today.AddDays(-1);
    private static readonly Frecuencia Mensual = Frecuencia.Create("Mensual").Value;
    private static readonly UsuarioId Usuario = UsuarioId.CreateFromDatabase(Guid.NewGuid());
    private static CuentaId Cuenta() => CuentaId.CreateFromDatabase(Guid.NewGuid());
    private static ConceptoId Concepto() => ConceptoId.CreateFromDatabase(Guid.NewGuid());
    private static FormaPagoId FormaPago() => FormaPagoId.CreateFromDatabase(Guid.NewGuid());

    [Theory]
    [InlineData(false, true)]  // misma fecha (pasada): se puede editar lo demás
    [InlineData(true, false)]  // otra fecha pasada: se rechaza
    public void Ingreso_programado(bool cambiarAOtraPasada, bool esperado)
    {
        var ingreso = IngresoProgramado.Create(Cantidad.CreateFromDatabase(0), Pasada, Concepto(), null, Mensual, null, Cuenta(), FormaPago(), "job", Usuario);

        var r = ingreso.Update(Cantidad.CreateFromDatabase(0), cambiarAOtraPasada ? Pasada.AddDays(-1) : Pasada, ingreso.ConceptoId, null, null,
            ingreso.CuentaId, ingreso.FormaPagoId, Mensual, true);

        Assert.Equal(esperado, r.IsSuccess);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Gasto_programado(bool cambiarAOtraPasada, bool esperado)
    {
        var gasto = GastoProgramado.Create(Cantidad.CreateFromDatabase(40), Pasada, Concepto(), null, Mensual, null, Cuenta(), FormaPago(), Usuario, "job");

        var r = gasto.Update(Cantidad.CreateFromDatabase(45), cambiarAOtraPasada ? Pasada.AddDays(-1) : Pasada, gasto.ConceptoId,
            ProveedorId.CreateFromDatabase(Guid.Empty), PersonaId.CreateFromDatabase(Guid.Empty), gasto.CuentaId, gasto.FormaPagoId, Mensual, true);

        Assert.Equal(esperado, r.IsSuccess);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Traspaso_programado(bool cambiarAOtraPasada, bool esperado)
    {
        var traspaso = TraspasoProgramado.Create(Cuenta(), Cuenta(), Cantidad.CreateFromDatabase(100), Pasada, Mensual, Usuario, "job").Value;

        var r = traspaso.Update(traspaso.CuentaOrigenId, traspaso.CuentaDestinoId, Cantidad.CreateFromDatabase(150),
            cambiarAOtraPasada ? Pasada.AddDays(-1) : Pasada, Mensual, true);

        Assert.Equal(esperado, r.IsSuccess);
    }

    [Fact]
    public void Una_fecha_futura_siempre_se_acepta()
    {
        var gasto = GastoProgramado.Create(Cantidad.CreateFromDatabase(40), Pasada, Concepto(), null, Mensual, null, Cuenta(), FormaPago(), Usuario, "job");

        var r = gasto.Update(Cantidad.CreateFromDatabase(40), DateTime.Today.AddDays(10), gasto.ConceptoId,
            ProveedorId.CreateFromDatabase(Guid.Empty), PersonaId.CreateFromDatabase(Guid.Empty), gasto.CuentaId, gasto.FormaPagoId, Mensual, true);

        Assert.True(r.IsSuccess);
    }
}
