using Kash.Domain;
using Kash.Shared.Domain.ValueObjects.Ids;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations.Configurations
{
    public class PresupuestoCategoriaConfiguration : IEntityTypeConfiguration<PresupuestoCategoria>
    {
        public void Configure(EntityTypeBuilder<PresupuestoCategoria> builder)
        {
            builder.ToTable("presupuestos_categoria");
            builder.HasKey(e => e.Id);
            builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd().HasConversion(
                id => id.Value,
                value => PresupuestoCategoriaId.CreateFromDatabase(value));

            builder.Property(e => e.CategoriaId)
                .HasColumnName("id_categoria")
                .IsRequired()
                .HasConversion(
                    categoriaId => categoriaId.Value,
                    value => CategoriaId.CreateFromDatabase(value));

            builder.Property(e => e.ImporteMensual)
                .HasColumnName("importe_mensual")
                .HasColumnType("decimal(18,2)")
                .IsRequired();

            builder.Property(e => e.UsuarioId)
                .HasColumnName("id_usuario")
                .IsRequired()
                .HasConversion(
                    usuarioId => usuarioId.Value,
                    value => UsuarioId.CreateFromDatabase(value));

            builder.Property(e => e.FechaCreacion)
                .HasColumnName("fecha_creacion")
                .IsRequired()
                .ValueGeneratedOnAdd();

            builder.Property(e => e.FechaCreacion)
                .Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

            // Un único presupuesto por categoría y usuario.
            builder.HasIndex(e => new { e.UsuarioId, e.CategoriaId })
                .IsUnique()
                .HasDatabaseName("ux_presupuestos_categoria_usuario_categoria");
        }
    }
}
