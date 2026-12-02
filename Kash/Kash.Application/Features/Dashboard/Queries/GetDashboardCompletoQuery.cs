using SergioIzq.Application.Kernel.Messaging;
using Kash.Shared.Application.Dtos;

namespace Kash.Application.Features.Dashboard.Queries;

/// <summary>
/// Todo el dashboard en una petición. <paramref name="Hoy"/> es la fecha local del usuario
/// (el servidor puede estar en otra zona horaria).
/// </summary>
public sealed record GetDashboardCompletoQuery(Guid UsuarioId, DateTime Hoy) : IQuery<DashboardCompletoDto>;

/// <summary>Gastos de un periodo agrupados por categoría y etiquetas (al cambiar de periodo en el dashboard).</summary>
public sealed record GetGastosCategoriaQuery(Guid UsuarioId, DateTime Desde, DateTime Hasta) : IQuery<List<GastoCategoriaEtiquetasDto>>;
