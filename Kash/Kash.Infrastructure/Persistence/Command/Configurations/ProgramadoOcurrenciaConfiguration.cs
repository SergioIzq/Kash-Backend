using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class ProgramadoOcurrenciaConfiguration : IEntityTypeConfiguration<ProgramadoOcurrenciaRecord>
{
    public void Configure(EntityTypeBuilder<ProgramadoOcurrenciaRecord> b)
    {
        b.ToTable("programado_ocurrencias");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)");
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.TipoProgramado).HasColumnName("tipo_programado").HasMaxLength(10).IsRequired();
        b.Property(r => r.ProgramadoId).HasColumnName("id_programado").HasColumnType("binary(16)");
        b.Property(r => r.FechaPrevista).HasColumnName("fecha_prevista");
        b.Property(r => r.VentanaDesde).HasColumnName("ventana_desde");
        b.Property(r => r.VentanaHasta).HasColumnName("ventana_hasta");
        b.Property(r => r.Estado).HasColumnName("estado").HasMaxLength(10).IsRequired();
        b.Property(r => r.MovimientoKashId).HasColumnName("id_movimiento_kash").HasColumnType("binary(16)");
        b.Property(r => r.BancaMovimientoId).HasColumnName("id_banca_movimiento").HasColumnType("binary(16)");
        b.Property(r => r.FechaActualizacion).HasColumnName("fecha_actualizacion");
        // Una por programado y día previsto: la sincronización y Hangfire no pueden registrar dos veces la misma.
        b.HasIndex(r => new { r.TipoProgramado, r.ProgramadoId, r.FechaPrevista }).IsUnique()
            .HasDatabaseName("ux_programado_ocurrencias_programado_fecha");
        b.HasIndex(r => new { r.UsuarioId, r.Estado }).HasDatabaseName("idx_programado_ocurrencias_usuario_estado");
        b.HasIndex(r => r.BancaMovimientoId).HasDatabaseName("idx_programado_ocurrencias_banca_movimiento");
    }
}
