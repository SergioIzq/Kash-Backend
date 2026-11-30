using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kash.Application.Interfaces;
using Kash.Domain;
using Kash.Infrastructure.Persistence.Command;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;

namespace Kash.Infrastructure.Services;

/// <summary>
/// "MERCADONA, S.A." ↔ "Mercadona": compara nombres normalizados para no crear proveedores duplicados.
/// Registrado por el escaneo de Kash.Infrastructure.Services (Scrutor).
/// </summary>
public sealed class ProveedorCoincidenciaService : IProveedorCoincidencia
{
    private const int MinimoParcial = 4;
    private static readonly HashSet<string> SufijosSocietarios = ["SA", "SL", "SLU", "SAU", "SC", "CB"];

    private readonly KashDbContext _context;

    public ProveedorCoincidenciaService(KashDbContext context) => _context = context;

    public async Task<Guid?> BuscarAsync(Guid usuarioId, string nombre, CancellationToken cancellationToken = default)
    {
        var objetivo = Normalizar(nombre);
        if (objetivo.Length == 0) return null;

        var usuario = UsuarioId.CreateFromDatabase(usuarioId);
        var proveedores = await _context.Set<Proveedor>().AsNoTracking()
            .Where(p => p.UsuarioId == usuario)
            .Select(p => new { p.Id, p.Nombre })
            .ToListAsync(cancellationToken);
        var candidatos = proveedores.Select(p => (Id: p.Id.Value, Nombre: Normalizar(p.Nombre.Value))).ToList();

        var exacto = candidatos.FirstOrDefault(c => c.Nombre == objetivo);
        if (exacto.Id != Guid.Empty) return exacto.Id;

        if (objetivo.Length < MinimoParcial) return null;
        var parciales = candidatos
            .Where(c => c.Nombre.Length >= MinimoParcial && (c.Nombre.Contains(objetivo) || objetivo.Contains(c.Nombre)))
            .ToList();
        return parciales.Count == 1 ? parciales[0].Id : null;
    }

    /// <summary>Mayúsculas, sin acentos ni puntuación y sin sufijos societarios finales: "Mercadona, S.A." → "MERCADONA".</summary>
    internal static string Normalizar(string nombre)
    {
        var sinAcentos = new string(nombre.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .ToArray());

        // Los puntos se quitan sin dejar hueco para que "S.A." quede como "SA".
        var palabras = Regex.Replace(sinAcentos.ToUpperInvariant().Replace(".", ""), @"[^\p{L}\p{N}]+", " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        while (palabras.Count > 1 && SufijosSocietarios.Contains(palabras[^1]))
            palabras.RemoveAt(palabras.Count - 1);

        return string.Join(' ', palabras);
    }
}
