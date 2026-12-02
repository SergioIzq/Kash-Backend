namespace Kash.Shared.Application.Dtos
{
    /// <summary>
    /// Datos opcionales de un gasto o ingreso que viven fuera de su tabla: etiquetas,
    /// foto del ticket y la parte que corresponde a otra persona (gasto compartido).
    /// </summary>
    public record MovimientoExtraDto
    {
        public Guid MovimientoId { get; init; }
        public string Tipo { get; init; } = string.Empty;
        public string? Etiquetas { get; init; }
        public string? AdjuntoUrl { get; init; }
        public Guid? PersonaId { get; init; }
        public decimal? ImportePersona { get; init; }
        public bool Liquidado { get; init; }
    }

    /// <summary>Lo que una persona debe al usuario por gastos compartidos sin liquidar.</summary>
    public record SaldoPersonaDto
    {
        public Guid PersonaId { get; init; }
        public string PersonaNombre { get; init; } = string.Empty;
        public decimal Pendiente { get; init; }
        public int NumeroGastos { get; init; }
    }

    /// <summary>Total gastado con una etiqueta.</summary>
    public record EtiquetaResumenDto
    {
        public string Etiqueta { get; init; } = string.Empty;
        public decimal Total { get; init; }
        public int NumeroGastos { get; init; }
    }

    /// <summary>Fila interna para agregar etiquetas en memoria (etiquetas separadas por coma).</summary>
    public record EtiquetaGastoFila
    {
        public string Etiquetas { get; init; } = string.Empty;
        public decimal Importe { get; init; }
    }

    /// <summary>Objetivo de ahorro con su progreso.</summary>
    public record ObjetivoAhorroDto
    {
        public Guid Id { get; init; }
        public string Nombre { get; init; } = string.Empty;
        public decimal ImporteObjetivo { get; init; }
        public decimal ImporteAhorrado { get; init; }
        public DateTime? FechaLimite { get; init; }
        public DateTime FechaCreacion { get; init; }
        /// <summary>Cuenta ligada: ImporteAhorrado es su saldo.</summary>
        public Guid? CuentaId { get; init; }
        public string? CuentaNombre { get; init; }
    }
}
