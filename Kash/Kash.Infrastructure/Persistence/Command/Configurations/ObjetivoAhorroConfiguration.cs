using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class ObjetivoAhorroConfiguration : IEntityTypeConfiguration<ObjetivoAhorroRecord>
{
    public void Configure(EntityTypeBuilder<ObjetivoAhorroRecord> builder)
    {
        builder.ToTable("objetivos_ahorro");
        builder.HasKey(record => record.Id);

        builder.Property(record => record.Id)
            .HasColumnName("id")
            .HasColumnType("binary(16)");
        builder.Property(record => record.UsuarioId)
            .HasColumnName("id_usuario")
            .HasColumnType("binary(16)")
            .IsRequired();
        builder.Property(record => record.Nombre)
            .HasColumnName("nombre")
            .HasMaxLength(100)
            .IsRequired();
        builder.Property(record => record.ImporteObjetivo)
            .HasColumnName("importe_objetivo")
            .HasColumnType("decimal(18,2)");
        builder.Property(record => record.CuentaId)
            .HasColumnName("id_cuenta")
            .HasColumnType("binary(16)");
        builder.Property(record => record.ImporteAhorrado)
            .HasColumnName("importe_ahorrado")
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m);
        builder.Property(record => record.FechaLimite)
            .HasColumnName("fecha_limite")
            .HasColumnType("date");
        builder.Property(record => record.FechaCreacion)
            .HasColumnName("fecha_creacion")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.HasIndex(record => record.UsuarioId)
            .HasDatabaseName("idx_objetivos_ahorro_usuario");
    }
}
