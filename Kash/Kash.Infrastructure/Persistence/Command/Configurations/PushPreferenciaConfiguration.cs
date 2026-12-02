using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class PushPreferenciaConfiguration : IEntityTypeConfiguration<PushPreferenciaRecord>
{
    public void Configure(EntityTypeBuilder<PushPreferenciaRecord> builder)
    {
        builder.ToTable("push_preferencias");
        builder.HasKey(r => r.UsuarioId);

        builder.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        builder.Property(r => r.Banco).HasColumnName("banco");
        builder.Property(r => r.Presupuesto).HasColumnName("presupuesto");
        builder.Property(r => r.Programados).HasColumnName("programados");
        builder.Property(r => r.Resumen).HasColumnName("resumen");
        builder.Property(r => r.FechaActualizacion).HasColumnName("fecha_actualizacion").HasDefaultValueSql("CURRENT_TIMESTAMP");
    }
}

public sealed class PushAvisoEnviadoConfiguration : IEntityTypeConfiguration<PushAvisoEnviadoRecord>
{
    public void Configure(EntityTypeBuilder<PushAvisoEnviadoRecord> builder)
    {
        builder.ToTable("push_avisos_enviados");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)");
        builder.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)").IsRequired();
        builder.Property(r => r.Clave).HasColumnName("clave").HasMaxLength(150).IsRequired();
        builder.Property(r => r.Fecha).HasColumnName("fecha").HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.HasIndex(r => new { r.UsuarioId, r.Clave }).IsUnique().HasDatabaseName("ux_push_avisos_usuario_clave");
        builder.HasIndex(r => r.Fecha).HasDatabaseName("idx_push_avisos_fecha");
    }
}
