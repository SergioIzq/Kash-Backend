namespace Kash.Shared.Application.Dtos
{
    /// <summary>
    /// Presupuesto mensual de una categoría (espejo de la entidad, usado por el update genérico).
    /// </summary>
    public record PresupuestoCategoriaDto
    {
        public Guid Id { get; init; }
        public Guid CategoriaId { get; init; }
        public decimal ImporteMensual { get; init; }
        public Guid UsuarioId { get; init; }
        public DateTime FechaCreacion { get; init; }
    }

    /// <summary>
    /// Presupuesto con el nombre de la categoría, para listarlos en el cliente.
    /// </summary>
    public record PresupuestoCategoriaListadoDto
    {
        public Guid Id { get; init; }
        public Guid CategoriaId { get; init; }
        public string CategoriaNombre { get; init; } = string.Empty;
        public decimal ImporteMensual { get; init; }
    }
}
