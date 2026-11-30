using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;

namespace Kash.Infrastructure.Services;

/// <summary>
/// Clasifica líneas de extracto con, por orden:
/// 1. historial: cómo categorizó el usuario un movimiento anterior con el mismo texto (sin números);
/// 2. proveedor: un proveedor del usuario cuyo nombre aparece en el texto, con su concepto habitual;
/// 3. comercio: una lista de comercios habituales, solo si el usuario ya tiene esa categoría o concepto.
/// Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor).
/// </summary>
public sealed class ClasificadorMovimientosService : IClasificadorMovimientos
{
    // Suficiente para aprender sin cargar toda la historia de un usuario veterano.
    private const int MaxHistorial = 3000;
    private const int MinimoProveedor = 4;

    private readonly KashDbContext _context;

    public ClasificadorMovimientosService(KashDbContext context) => _context = context;

    public async Task<ClasificarMovimiento> PrepararAsync(
        Guid usuarioId, string conceptoPorDefecto, IEnumerable<string> categoriasPorDefecto, CancellationToken cancellationToken = default)
    {
        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var porDefecto = categoriasPorDefecto.Append(conceptoPorDefecto).Select(ProveedorCoincidenciaService.Normalizar).ToHashSet();

        // --- Catálogo del usuario ---
        var categorias = (await _context.Set<Categoria>().AsNoTracking()
                .Where(c => c.IdUsuario == usuario).Select(c => new { c.Id, c.Nombre }).ToListAsync(cancellationToken))
            .ToDictionary(c => c.Id.Value, c => c.Nombre.Value);
        var conceptos = (await _context.Set<Concepto>().AsNoTracking()
                .Where(c => c.UsuarioId == usuario).Select(c => new { c.Id, c.Nombre, c.CategoriaId }).ToListAsync(cancellationToken))
            .Where(c => categorias.ContainsKey(c.CategoriaId.Value))
            .ToDictionary(c => c.Id.Value, c => (Concepto: c.Nombre.Value, Categoria: categorias[c.CategoriaId.Value]));

        // Conceptos que valen como clasificación (no "Importado del banco" / "Sin clasificar").
        bool Util(Guid conceptoId) => conceptos.TryGetValue(conceptoId, out var c)
            && !porDefecto.Contains(ProveedorCoincidenciaService.Normalizar(c.Concepto))
            && !porDefecto.Contains(ProveedorCoincidenciaService.Normalizar(c.Categoria));

        // --- Historial (más reciente primero, para desempatar a favor de lo último) ---
        var gastos = (await _context.Set<Gasto>().AsNoTracking()
                .Where(g => g.UsuarioId == usuario)
                .OrderByDescending(g => g.Fecha).ThenByDescending(g => g.FechaCreacion)
                .Take(MaxHistorial)
                .Select(g => new { g.ConceptoId, g.ProveedorId, g.Descripcion })
                .ToListAsync(cancellationToken))
            .Select(g => (Concepto: g.ConceptoId.Value, Proveedor: g.ProveedorId?.Value, Texto: g.Descripcion?.ToString()))
            .Where(g => Util(g.Concepto))
            .ToList();
        var ingresos = (await _context.Set<Ingreso>().AsNoTracking()
                .Where(i => i.UsuarioId == usuario)
                .OrderByDescending(i => i.Fecha).ThenByDescending(i => i.FechaCreacion)
                .Take(MaxHistorial)
                .Select(i => new { i.ConceptoId, i.Descripcion })
                .ToListAsync(cancellationToken))
            .Select(i => (Concepto: i.ConceptoId.Value, Texto: i.Descripcion?.ToString()))
            .Where(i => Util(i.Concepto))
            .ToList();

        var porTextoGasto = ModaPorClave(gastos.Select(g => (Clave(g.Texto), g.Concepto)));
        var porTextoIngreso = ModaPorClave(ingresos.Select(i => (Clave(i.Texto), i.Concepto)));

        // Proveedores con su concepto habitual; los nombres más largos primero ("Mercadona Online" antes que "Mercadona").
        var proveedores = (await _context.Set<Proveedor>().AsNoTracking()
                .Where(p => p.UsuarioId == usuario).Select(p => new { p.Id, p.Nombre }).ToListAsync(cancellationToken))
            .Select(p => (Nombre: p.Nombre.Value, Clave: ProveedorCoincidenciaService.Normalizar(p.Nombre.Value),
                Concepto: Moda(gastos.Where(g => g.Proveedor == p.Id.Value).Select(g => g.Concepto))))
            .Where(p => p.Clave.Length >= MinimoProveedor && p.Concepto is not null)
            .OrderByDescending(p => p.Clave.Length)
            .ToList();

        // Comercios habituales resueltos contra el catálogo del usuario.
        var conceptosPorNombre = conceptos.Values
            .GroupBy(c => ProveedorCoincidenciaService.Normalizar(c.Concepto))
            .ToDictionary(g => g.Key, g => g.First());
        var categoriasPorNombre = categorias.Values
            .GroupBy(ProveedorCoincidenciaService.Normalizar)
            .ToDictionary(g => g.Key, g => g.First());
        ClasificacionSugerida Sugerencia(Guid conceptoId, string? proveedor, string origen)
            => new(conceptos[conceptoId].Categoria, conceptos[conceptoId].Concepto, proveedor, origen);

        return (descripcion, esGasto) =>
        {
            var clave = Clave(descripcion);
            if (clave.Length == 0) return null;

            // 1. Historial con el mismo texto
            if ((esGasto ? porTextoGasto : porTextoIngreso).TryGetValue(clave, out var conceptoHistorial))
            {
                var proveedorHistorial = esGasto ? proveedores.FirstOrDefault(p => ContienePalabras(clave, p.Clave)).Nombre : null;
                return Sugerencia(conceptoHistorial, proveedorHistorial, "historial");
            }

            // 2. Proveedor del usuario nombrado en el texto
            if (esGasto)
            {
                var proveedor = proveedores.FirstOrDefault(p => ContienePalabras(clave, p.Clave));
                if (proveedor.Concepto is { } conceptoProveedor)
                    return Sugerencia(conceptoProveedor, proveedor.Nombre, "proveedor");
            }

            // 3. Comercio habitual, solo con categorías/conceptos que ya existen
            foreach (var comercio in ComerciosHabituales.Lista.Where(c => c.EsGasto == esGasto))
            {
                if (!comercio.Palabras.Any(p => ContienePalabras(clave, p))) continue;

                var concepto = comercio.Conceptos.Select(c => conceptosPorNombre.GetValueOrDefault(c)).FirstOrDefault(c => c.Concepto is not null);
                if (concepto.Concepto is not null)
                    return new ClasificacionSugerida(concepto.Categoria, concepto.Concepto, null, "comercio");

                var categoria = comercio.Categorias.Select(c => categoriasPorNombre.GetValueOrDefault(c)).FirstOrDefault(c => c is not null);
                if (categoria is not null)
                    return new ClasificacionSugerida(categoria, conceptoPorDefecto, null, "comercio");
            }

            return null;
        };
    }

    /// <summary>
    /// Texto comparable de una línea de extracto: normalizado y sin palabras con números (fechas, tarjetas,
    /// referencias), para que "COMPRA TARJ. 5402XX1234 MERCADONA 12/03" y la del mes siguiente coincidan.
    /// Aquí el punto separa palabras ("NETFLIX.COM" → "NETFLIX COM"), a diferencia de los nombres ("S.A." → "SA").
    /// </summary>
    internal static string Clave(string? texto)
        => string.IsNullOrWhiteSpace(texto)
            ? ""
            : string.Join(' ', ProveedorCoincidenciaService.Normalizar(texto.Replace('.', ' '))
                .Split(' ').Where(p => p.Length > 0 && !p.Any(char.IsDigit)));

    /// <summary>Palabras completas: "DIA" no coincide dentro de "MEDIA".</summary>
    private static bool ContienePalabras(string clave, string palabras) => $" {clave} ".Contains($" {palabras} ");

    private static Dictionary<string, Guid> ModaPorClave(IEnumerable<(string Clave, Guid Concepto)> filas)
        => filas.Where(f => f.Clave.Length > 0)
            .GroupBy(f => f.Clave)
            .ToDictionary(g => g.Key, g => Moda(g.Select(f => f.Concepto))!.Value);

    /// <summary>El más repetido; en empate, el primero (el más reciente).</summary>
    private static Guid? Moda(IEnumerable<Guid> valores)
        => valores.GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => (Guid?)g.Key).FirstOrDefault();
}

/// <summary>
/// Comercios y textos bancarios habituales en España. Palabras ya normalizadas (mayúsculas, sin acentos).
/// Conceptos y categorías son los nombres que se buscan en el catálogo del usuario, por orden de preferencia.
/// </summary>
internal static class ComerciosHabituales
{
    public sealed record Comercio(bool EsGasto, string[] Palabras, string[] Conceptos, string[] Categorias);

    public static readonly Comercio[] Lista =
    [
        new(true, ["MERCADONA", "LIDL", "CARREFOUR", "DIA", "ALDI", "EROSKI", "CAPRABO", "CONSUM", "ALCAMPO", "HIPERCOR",
                   "SUPERCOR", "AHORRAMAS", "BONPREU", "CONDIS", "GADIS", "FROIZ", "MASYMAS", "SPAR", "SUPERMERCADO", "SUPERMERCADOS"],
            ["SUPERMERCADO", "COMPRA", "ALIMENTACION", "COMIDA"], ["ALIMENTACION", "SUPERMERCADO", "COMIDA"]),
        new(true, ["REPSOL", "CEPSA", "GALP", "BP", "SHELL", "PETRONOR", "PLENOIL", "BALLENOIL", "GASOLINERA", "ESTACION DE SERVICIO"],
            ["GASOLINA", "COMBUSTIBLE", "CARBURANTE", "GASOIL"], ["TRANSPORTE", "COCHE", "VEHICULO", "COMBUSTIBLE"]),
        new(true, ["RESTAURANTE", "BAR", "CAFETERIA", "MCDONALDS", "BURGER KING", "TELEPIZZA", "DOMINOS", "KFC", "VIPS", "GOIKO",
                   "STARBUCKS", "GLOVO", "JUST EAT", "UBER EATS", "FOSTERS HOLLYWOOD", "TGB", "100 MONTADITOS"],
            ["RESTAURANTE", "RESTAURANTES", "COMIDA FUERA", "RESTAURACION", "CENA", "BAR"], ["RESTAURANTES", "RESTAURACION", "OCIO", "COMIDA"]),
        new(true, ["NETFLIX", "SPOTIFY", "HBO", "HBO MAX", "DISNEY", "DISNEY PLUS", "PRIME VIDEO", "DAZN", "APPLE COM BILL", "YOUTUBE PREMIUM", "FILMIN"],
            ["SUSCRIPCIONES", "SUSCRIPCION", "STREAMING"], ["SUSCRIPCIONES", "OCIO", "ENTRETENIMIENTO"]),
        new(true, ["AMAZON", "AMZN", "ALIEXPRESS", "SHEIN", "EBAY", "TEMU", "ZALANDO"],
            ["COMPRAS ONLINE", "AMAZON", "COMPRAS"], ["COMPRAS"]),
        new(true, ["ZARA", "PRIMARK", "BERSHKA", "PULL BEAR", "MANGO", "STRADIVARIUS", "DECATHLON", "EL CORTE INGLES", "LEFTIES", "H M"],
            ["ROPA", "CALZADO"], ["ROPA", "COMPRAS"]),
        new(true, ["IBERDROLA", "ENDESA", "NATURGY", "HOLALUZ", "TOTALENERGIES", "REPSOL LUZ", "CANAL DE ISABEL II", "AIGUES", "AGUAS"],
            ["LUZ", "ELECTRICIDAD", "AGUA", "GAS", "SUMINISTROS"], ["SUMINISTROS", "HOGAR", "VIVIENDA", "CASA"]),
        new(true, ["MOVISTAR", "VODAFONE", "ORANGE", "YOIGO", "DIGI", "MASMOVIL", "PEPEPHONE", "LOWI", "SIMYO", "JAZZTEL", "O2"],
            ["TELEFONO", "MOVIL", "INTERNET", "TELEFONIA", "FIBRA"], ["TELEFONIA", "SUMINISTROS", "HOGAR"]),
        new(true, ["RENFE", "METRO", "TMB", "EMT", "CABIFY", "UBER", "BOLT", "BLABLACAR", "ALSA", "VUELING", "RYANAIR", "IBERIA", "PEAJE", "AUTOPISTA", "PARKING", "APARCAMIENTO"],
            ["TRANSPORTE", "TRANSPORTE PUBLICO", "TAXI", "VIAJES", "PARKING"], ["TRANSPORTE", "VIAJES"]),
        new(true, ["FARMACIA", "CLINICA", "DENTAL", "DENTISTA", "HOSPITAL", "OPTICA", "FISIOTERAPIA"],
            ["FARMACIA", "SALUD", "MEDICO", "MEDICINAS"], ["SALUD"]),
        new(true, ["GIMNASIO", "GYM", "BASIC FIT", "MCFIT", "ALTAFIT", "VIVAGYM", "ANYTIME FITNESS"],
            ["GIMNASIO", "DEPORTE"], ["DEPORTE", "SALUD"]),
        new(true, ["MAPFRE", "MUTUA MADRILENA", "LINEA DIRECTA", "ALLIANZ", "AXA", "SANITAS", "ADESLAS", "DKV", "GENERALI", "SEGURCAIXA"],
            ["SEGURO", "SEGUROS"], ["SEGUROS"]),
        new(true, ["COMISION", "COMISIONES", "CUOTA TARJETA", "MANTENIMIENTO CUENTA"],
            ["COMISIONES", "COMISION", "COMISION BANCARIA", "GASTOS BANCARIOS"], ["BANCO", "COMISIONES", "GASTOS BANCARIOS"]),
        new(true, ["REINTEGRO", "CAJERO", "RETIRADA EFECTIVO"],
            ["RETIRADA EFECTIVO", "CAJERO", "EFECTIVO"], ["EFECTIVO"]),
        new(false, ["NOMINA", "NOMINAS", "SALARIO"],
            ["NOMINA", "SALARIO", "SUELDO"], ["NOMINA", "SALARIO", "TRABAJO", "INGRESOS"]),
        new(false, ["PENSION", "PRESTACION", "SEPE", "INSS"],
            ["PENSION", "PRESTACION", "DESEMPLEO"], ["PRESTACIONES", "INGRESOS"]),
    ];
}
