using Kash.Application.Features.Programados;
using Kash.Domain;
using Xunit;

namespace Kash.Tests;

public class EncajeProgramadoTests
{
    private static readonly Guid Cuenta = Guid.NewGuid();
    private static readonly DateTime Dia5 = new(2026, 12, 5);

    private static ProgramadoEsperable Gasto(string nombre, decimal importe, string? huella = null, decimal? margen = null,
        string frecuencia = "Mensual", DateTime? ancla = null) =>
        new(TipoProgramado.Gasto, Guid.NewGuid(), nombre, importe, margen is not null, margen, huella, frecuencia,
            ancla ?? new DateTime(2026, 1, 5), Cuenta, null);

    private static MovimientoBancoEncaje Cargo(decimal importe, string descripcion, DateTime? fecha = null) =>
        new(Cuenta, true, fecha ?? Dia5, importe, descripcion);

    private static ResultadoEncaje Encajar(MovimientoBancoEncaje mov, params ProgramadoEsperable[] programados) =>
        EncajeProgramado.Clasificar(mov, EncajeProgramado.Candidatas(mov, programados, (_, _) => true));

    [Fact]
    public void La_ventana_depende_de_la_frecuencia_y_no_solapa_ocurrencias()
    {
        Assert.Equal((new DateTime(2026, 11, 30), new DateTime(2026, 12, 12)), EncajeProgramado.Ventana("Mensual", Dia5));
        Assert.Equal((new DateTime(2026, 12, 3), new DateTime(2026, 12, 8)), EncajeProgramado.Ventana("Semanal", Dia5));
        Assert.Equal((Dia5, Dia5), EncajeProgramado.Ventana("Diario", Dia5));
        var (antes, despues) = EncajeProgramado.DiasVentana("Semanal");
        Assert.True(antes + despues < 7);
    }

    [Fact]
    public void La_huella_es_la_contraparte_en_mayusculas()
    {
        Assert.Equal("IBERDROLA", EncajeProgramado.Huella("Iberdrola · RECIBO 2026/12 REF 1234"));
        Assert.Null(EncajeProgramado.Huella(""));
    }

    [Fact]
    public void Importe_variable_encaja_dentro_del_margen_y_el_fijo_solo_exacto()
    {
        Assert.True(EncajeProgramado.ImporteEncaja(Gasto("Luz", 50m, margen: 20), 53.27m));
        Assert.False(EncajeProgramado.ImporteEncaja(Gasto("Luz", 50m, margen: 20), 60.01m));
        Assert.False(EncajeProgramado.ImporteEncaja(Gasto("Netflix", 9.99m), 12.99m));
        Assert.True(EncajeProgramado.ImporteEncaja(Gasto("Netflix", 9.99m), 9.99m));
    }

    [Fact]
    public void Con_huella_y_margen_es_seguro()
    {
        var luz = Gasto("Luz", 50m, "IBERDROLA", 20);
        var r = Encajar(Cargo(53.27m, "IBERDROLA · RECIBO LUZ"), luz, Gasto("Alquiler", 700m));
        Assert.Equal(NivelEncaje.Seguro, r.Nivel);
        Assert.Equal(luz, r.Candidatas.Single().Programado);
        Assert.Equal(Dia5, r.Candidatas.Single().FechaPrevista);
    }

    [Fact]
    public void Sin_huella_es_seguro_solo_con_importe_exacto_y_candidata_unica()
    {
        Assert.Equal(NivelEncaje.Seguro, Encajar(Cargo(9.99m, "NETFLIX.COM · SUSCRIPCION"), Gasto("Netflix", 9.99m)).Nivel);

        var dos = Encajar(Cargo(9.99m, "NETFLIX.COM · SUSCRIPCION"), Gasto("Netflix", 9.99m), Gasto("Spotify", 9.99m));
        Assert.Equal(NivelEncaje.Dudoso, dos.Nivel);
        Assert.Equal(2, dos.Candidatas.Count);
    }

    [Fact]
    public void Importe_variable_sin_huella_es_dudoso()
    {
        var r = Encajar(Cargo(53.27m, "IBERDROLA · RECIBO LUZ"), Gasto("Luz", 50m, margen: 20));
        Assert.Equal(NivelEncaje.Dudoso, r.Nivel);
        Assert.Equal("IBERDROLA", r.Huella);
    }

    [Fact]
    public void Huella_distinta_con_importe_exacto_es_dudoso()
    {
        var r = Encajar(Cargo(9.99m, "NFLX · SUSCRIPCION"), Gasto("Netflix", 9.99m, "NETFLIX.COM"));
        Assert.Equal(NivelEncaje.Dudoso, r.Nivel);
    }

    [Fact]
    public void Sin_importe_ni_huella_no_es_candidata()
    {
        var r = Encajar(Cargo(23.10m, "MERCADONA · COMPRA TARJ"), Gasto("Luz", 50m, "IBERDROLA", 20));
        Assert.Equal(NivelEncaje.SinCandidatas, r.Nivel);
    }

    [Fact]
    public void Fuera_de_la_ventana_no_es_candidata()
    {
        var r = Encajar(Cargo(9.99m, "NETFLIX.COM · SUSCRIPCION", new DateTime(2026, 12, 20)), Gasto("Netflix", 9.99m));
        Assert.Equal(NivelEncaje.SinCandidatas, r.Nivel);
    }

    [Fact]
    public void El_banco_puede_llegar_antes_de_la_fecha_prevista()
    {
        var r = Encajar(Cargo(9.99m, "NETFLIX.COM · SUSCRIPCION", new DateTime(2026, 12, 2)), Gasto("Netflix", 9.99m));
        Assert.Equal(NivelEncaje.Seguro, r.Nivel);
        Assert.Equal(Dia5, r.Candidatas.Single().FechaPrevista);
    }

    [Fact]
    public void Otra_cuenta_u_otro_sentido_no_es_candidata()
    {
        var netflix = Gasto("Netflix", 9.99m);
        Assert.Empty(EncajeProgramado.Candidatas(Cargo(9.99m, "NETFLIX") with { CuentaKashId = Guid.NewGuid() }, [netflix], (_, _) => true));
        Assert.Empty(EncajeProgramado.Candidatas(Cargo(9.99m, "NETFLIX") with { EsGasto = false }, [netflix], (_, _) => true));
    }

    [Fact]
    public void Una_ocurrencia_no_disponible_no_es_candidata()
    {
        var netflix = Gasto("Netflix", 9.99m);
        Assert.Empty(EncajeProgramado.Candidatas(Cargo(9.99m, "NETFLIX"), [netflix], (_, d) => d != Dia5));
    }

    [Fact]
    public void Un_traspaso_encaja_por_la_salida_del_origen_y_por_la_entrada_del_destino()
    {
        var destino = Guid.NewGuid();
        var traspaso = new ProgramadoEsperable(TipoProgramado.Traspaso, Guid.NewGuid(), "Ahorro", 200m, false, null, null,
            "Mensual", new DateTime(2026, 1, 5), Cuenta, destino);
        Assert.Single(EncajeProgramado.Candidatas(Cargo(200m, "TRASPASO"), [traspaso], (_, _) => true));
        Assert.Single(EncajeProgramado.Candidatas(new MovimientoBancoEncaje(destino, false, Dia5, 200m, "TRASPASO"), [traspaso], (_, _) => true));
    }

    [Fact]
    public void El_margen_se_valida_entre_1_y_100_y_vale_20_por_defecto()
    {
        Assert.Equal(20m, ImporteProgramado.Margen(true, null).Value);
        Assert.Null(ImporteProgramado.Margen(false, 50).Value);
        Assert.True(ImporteProgramado.Margen(true, 0).IsFailure);
        Assert.True(ImporteProgramado.Margen(true, 101).IsFailure);
    }
}
