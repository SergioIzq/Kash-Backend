using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class NotificacionEstadoConfiguration : IEntityTypeConfiguration<NotificacionEstadoRecord>
{
    public void Configure(EntityTypeBuilder<NotificacionEstadoRecord> builder)
    {
        builder.ToTable("notificaciones_estado");
        builder.HasKey(r => new { r.UsuarioId, r.Clave });

        builder.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        builder.Property(r => r.Clave).HasColumnName("clave").HasMaxLength(200);
        // Sin valor por defecto en BD: EF no envía un bool igual al de la CLR y la BD pondría el suyo.
        builder.Property(r => r.Leida).HasColumnName("leida");
        builder.Property(r => r.Descartada).HasColumnName("descartada");
        builder.Property(r => r.FechaActualizacion).HasColumnName("fecha_actualizacion");

        builder.HasIndex(r => r.FechaActualizacion).HasDatabaseName("idx_notificaciones_estado_fecha");
    }
}
