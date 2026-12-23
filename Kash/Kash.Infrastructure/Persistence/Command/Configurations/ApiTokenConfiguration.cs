using Kash.Domain;
using Kash.Infrastructure.Persistence.Command.Entities;
using Kash.Infrastructure.Services.Auth;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class ApiTokenConfiguration : IEntityTypeConfiguration<ApiTokenRecord>
{
    public void Configure(EntityTypeBuilder<ApiTokenRecord> builder)
    {
        builder.ToTable("usuario_api_tokens");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)").ValueGeneratedNever();
        builder.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)")
            .HasConversion(id => id.Value, value => UsuarioId.CreateFromDatabase(value));
        builder.Property(r => r.Nombre).HasColumnName("nombre").HasMaxLength(ApiTokenService.MaxLongitudNombre);
        builder.Property(r => r.Permiso).HasColumnName("permiso").HasMaxLength(20);
        builder.Property(r => r.Hash).HasColumnName("hash").HasMaxLength(64); // SHA-256 en hexadecimal
        builder.Property(r => r.FechaCreacion).HasColumnName("fecha_creacion");

        builder.HasIndex(r => r.Hash).IsUnique().HasDatabaseName("idx_usuario_api_tokens_hash");
        builder.HasOne<Usuario>().WithMany().HasForeignKey(r => r.UsuarioId).OnDelete(DeleteBehavior.Cascade);
    }
}
