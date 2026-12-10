namespace Kash.Shared.Application.Dtos
{
    public record IngresoProgramadoDto
    {
        public Guid Id { get; init; }
        public decimal Importe { get; init; }
        /// <summary>% anual si es una cuenta remunerada (importe calculado sobre el saldo); null si el importe es fijo.</summary>
        public decimal? InteresAnual { get; init; }
        public DateTime FechaEjecucion { get; init; }
        public string? Descripcion { get; init; }

        // PROPIEDADES FALTANTES AÑADIDAS
        public string Frecuencia { get; init; } = string.Empty;
        public bool Activo { get; init; }
        public string HangfireJobId { get; init; } = string.Empty;

        /// <summary>El banco puede cobrar otro importe dentro de <see cref="MargenImporte"/> %.</summary>
        public bool ImporteVariable { get; init; }
        public decimal? MargenImporte { get; init; }
        /// <summary>Contraparte del banco aprendida para este programado.</summary>
        public string? Huella { get; init; }

        // Relaciones (Flattened)
        public Guid ConceptoId { get; init; }
        public string ConceptoNombre { get; init; } = string.Empty;
        public Guid CategoriaId { get; init; }
        public string CategoriaNombre { get; init; } = string.Empty;

        public Guid ClienteId { get; init; }
        public string ClienteNombre { get; init; } = string.Empty;

        public Guid PersonaId { get; init; }
        public string PersonaNombre { get; init; } = string.Empty;

        public Guid CuentaId { get; init; }
        public string CuentaNombre { get; init; } = string.Empty;

        public Guid FormaPagoId { get; init; }
        public string FormaPagoNombre { get; init; } = string.Empty;

        public Guid UsuarioId { get; init; }
    }
}
