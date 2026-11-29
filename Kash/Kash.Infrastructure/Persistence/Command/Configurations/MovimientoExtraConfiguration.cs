using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class MovimientoExtraConfiguration : IEntityTypeConfiguration<MovimientoExtraRecord>
{
    public void Configure(EntityTypeBuilder<MovimientoExtraRecord> builder)
    {
        builder.ToTable("movimientos_extra");
        builder.HasKey(record => new { record.MovimientoId, record.Tipo });

        builder.Property(record => record.MovimientoId)
            .HasColumnName("id_movimiento")
            .HasColumnType("binary(16)");
        builder.Property(record => record.Tipo)
            .HasColumnName("tipo")
            .HasMaxLength(10)
            .IsRequired();
        builder.Property(record => record.UsuarioId)
            .HasColumnName("id_usuario")
            .HasColumnType("binary(16)")
            .IsRequired();
        builder.Property(record => record.Etiquetas)
            .HasColumnName("etiquetas")
            .HasMaxLength(300);
        builder.Property(record => record.AdjuntoUrl)
            .HasColumnName("adjunto_url")
            .HasMaxLength(500);
        builder.Property(record => record.PersonaId)
            .HasColumnName("id_persona")
            .HasColumnType("binary(16)");
        builder.Property(record => record.ImportePersona)
            .HasColumnName("importe_persona")
            .HasColumnType("decimal(18,2)");
        builder.Property(record => record.Liquidado)
            .HasColumnName("liquidado")
            .HasDefaultValue(false);
        builder.Property(record => record.IngresoReembolsoId)
            .HasColumnName("id_ingreso_reembolso")
            .HasColumnType("binary(16)");
        builder.Property(record => record.FechaActualizacion)
            .HasColumnName("fecha_actualizacion")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.HasIndex(record => new { record.UsuarioId, record.Tipo })
            .HasDatabaseName("idx_movimientos_extra_usuario_tipo");
        builder.HasIndex(record => new { record.UsuarioId, record.PersonaId, record.Liquidado })
            .HasDatabaseName("idx_movimientos_extra_persona");
    }
}
