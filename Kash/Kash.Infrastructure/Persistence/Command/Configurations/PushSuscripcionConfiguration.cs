using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class PushSuscripcionConfiguration : IEntityTypeConfiguration<PushSuscripcionRecord>
{
    public void Configure(EntityTypeBuilder<PushSuscripcionRecord> builder)
    {
        builder.ToTable("push_suscripciones");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)");
        builder.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)").IsRequired();
        builder.Property(r => r.Endpoint).HasColumnName("endpoint").HasMaxLength(2000).IsRequired();
        builder.Property(r => r.EndpointHash).HasColumnName("endpoint_hash").HasColumnType("char(64)").IsRequired();
        builder.Property(r => r.P256dh).HasColumnName("p256dh").HasMaxLength(200).IsRequired();
        builder.Property(r => r.Auth).HasColumnName("auth").HasMaxLength(100).IsRequired();
        builder.Property(r => r.UserAgent).HasColumnName("user_agent").HasMaxLength(300);
        builder.Property(r => r.FechaCreacion).HasColumnName("fecha_creacion").HasDefaultValueSql("CURRENT_TIMESTAMP");
        builder.Property(r => r.UltimoEnvio).HasColumnName("ultimo_envio");

        builder.HasIndex(r => r.EndpointHash).IsUnique().HasDatabaseName("ux_push_suscripciones_endpoint");
        builder.HasIndex(r => r.UsuarioId).HasDatabaseName("idx_push_suscripciones_usuario");
    }
}
