namespace Kash.Application.Features.Banca;

/// <summary>
/// Lee la descripción de un movimiento del banco ("MERCADONA · COMPRA TARJ. 1234", con la contraparte delante
/// del " · ") para sacar el comercio y un texto estable con el que crear una regla.
/// </summary>
public static class PatronBanco
{
    private const string Separador = " · ";
    private static readonly char[] Cortes = "0123456789:*#".ToCharArray();

    /// <summary>Comercio o persona que va delante del " · "; null si no hay o viene enmascarado ("*****").</summary>
    public static string? Contraparte(string? descripcion)
    {
        var partes = (descripcion ?? "").Split(Separador);
        return partes.Length < 2 ? null : Limpiar(partes[0]);
    }

    /// <summary>
    /// Patrón para una regla: el primer trozo con letras, cortado antes de cifras, referencias o ":".
    /// Siempre es un trozo literal de la descripción, porque las reglas buscan "contiene".
    /// </summary>
    public static string? Sugerido(string? descripcion)
        => (descripcion ?? "").Split(Separador).Select(Limpiar).FirstOrDefault(p => p is not null);

    /// <summary>Palabras que no distinguen una cuenta de otra ("Cuenta ahorro", "Efectivo…").</summary>
    private static readonly HashSet<string> Genericas = new(StringComparer.OrdinalIgnoreCase)
    {
        "cuenta", "cuentas", "efectivo", "ahorro", "ahorros", "corriente", "nomina", "nómina", "banco", "bank", "tarjeta",
        "principal", "personal", "compartida", "conjunta", "credito", "crédito", "debito", "débito", "online", "digital"
    };

    /// <summary>
    /// Otra cuenta tuya cuyo nombre aparece en la descripción ("TRANSFERENCIA · TRADE REPUBLIC BANK" → "Efectivo Trade
    /// Republic"): es un traspaso aunque esa cuenta no esté vinculada. Gana la que más palabras distintivas comparte.
    /// </summary>
    public static Guid? CuentaMencionada(string? descripcion, Guid cuentaPropia, IReadOnlyDictionary<Guid, string> cuentas)
    {
        var palabras = Palabras(descripcion ?? "");
        if (palabras.Count == 0 || !cuentas.TryGetValue(cuentaPropia, out var propia)) return null;
        var dePropia = Palabras(propia);

        return cuentas
            .Where(c => c.Key != cuentaPropia)
            .Select(c => (c.Key, Coinciden: Palabras(c.Value).Count(p => !dePropia.Contains(p) && palabras.Contains(p))))
            .Where(c => c.Coinciden > 0)
            .OrderByDescending(c => c.Coinciden)
            .Select(c => (Guid?)c.Key)
            .FirstOrDefault();
    }

    private static HashSet<string> Palabras(string texto)
        => texto.Split(texto.Where(ch => !char.IsLetter(ch)).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Length >= 4 && !Genericas.Contains(p))
            .Select(p => p.ToLowerInvariant())
            .ToHashSet();

    private static string? Limpiar(string parte)
    {
        var corte = parte.IndexOfAny(Cortes);
        var texto = (corte >= 0 ? parte[..corte] : parte).Trim().TrimEnd('.', ',', '-', '/', ' ');
        return texto.Count(char.IsLetter) >= 3 ? texto : null;
    }
}

/// <summary>
/// Categoría probable según el código de comercio (MCC) que mandan algunos bancos. Solo propone categorías que
/// el usuario ya tiene (por nombre), para no llenarle el catálogo de categorías nuevas.
/// </summary>
public static class CategoriaMcc
{
    private static readonly (int Desde, int Hasta, string[] Nombres)[] Tabla =
    [
        (5411, 5412, ["Alimentación", "Supermercado", "Supermercados", "Comida"]),
        (5422, 5499, ["Alimentación", "Supermercado", "Supermercados", "Comida"]),
        (5811, 5814, ["Restaurantes", "Restauración", "Comer fuera", "Ocio"]),
        (5541, 5542, ["Combustible", "Gasolina", "Transporte", "Coche", "Vehículo"]),
        (4111, 4131, ["Transporte"]),
        (4784, 4784, ["Transporte", "Coche", "Vehículo"]),
        (7523, 7523, ["Transporte", "Coche", "Vehículo"]),
        (5912, 5912, ["Salud", "Farmacia"]),
        (8011, 8099, ["Salud"]),
        (5611, 5699, ["Ropa", "Compras"]),
        (5310, 5311, ["Compras"]),
        (5732, 5734, ["Tecnología", "Compras"]),
        (4812, 4816, ["Suministros", "Telefonía", "Telecomunicaciones", "Facturas"]),
        (4899, 4900, ["Suministros", "Facturas", "Hogar"]),
        (5200, 5251, ["Hogar"]),
        (5712, 5719, ["Hogar"]),
        (3000, 3299, ["Viajes"]),
        (4511, 4511, ["Viajes"]),
        (7011, 7011, ["Viajes"]),
        (4722, 4722, ["Viajes"]),
        (7832, 7832, ["Ocio"]),
        (7922, 7999, ["Ocio"]),
        (5815, 5818, ["Suscripciones", "Ocio"]),
        (8211, 8299, ["Educación"]),
        (7230, 7298, ["Cuidado personal", "Belleza", "Salud"]),
    ];

    /// <param name="categoriasUsuario">Nombre en minúsculas → nombre tal cual lo tiene el usuario.</param>
    public static string? Proponer(string? mcc, IReadOnlyDictionary<string, string> categoriasUsuario)
    {
        if (!int.TryParse(mcc, out var codigo)) return null;
        foreach (var (desde, hasta, nombres) in Tabla)
        {
            if (codigo < desde || codigo > hasta) continue;
            foreach (var nombre in nombres)
                if (categoriasUsuario.TryGetValue(nombre.ToLowerInvariant(), out var suya)) return suya;
        }
        return null;
    }
}
