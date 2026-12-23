using Kash.Infrastructure.Persistence.Command.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kash.Infrastructure.Persistence.Command.Configurations;

public sealed class BancaConfiguracionConfiguration : IEntityTypeConfiguration<BancaConfiguracionRecord>
{
    public void Configure(EntityTypeBuilder<BancaConfiguracionRecord> b)
    {
        b.ToTable("banca_configuracion");
        b.HasKey(r => r.UsuarioId);
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.ApplicationId).HasColumnName("application_id").HasMaxLength(100).IsRequired();
        b.Property(r => r.NombreAplicacion).HasColumnName("nombre_aplicacion").HasMaxLength(200);
        b.Property(r => r.ClavePrivadaCifrada).HasColumnName("clave_privada_cifrada").HasColumnType("text").IsRequired();
        b.Property(r => r.FechaActualizacion).HasColumnName("fecha_actualizacion");
        b.Property(r => r.AutoAceptar).HasColumnName("auto_aceptar");
    }
}

public sealed class BancaAutorizacionConfiguration : IEntityTypeConfiguration<BancaAutorizacionRecord>
{
    public void Configure(EntityTypeBuilder<BancaAutorizacionRecord> b)
    {
        b.ToTable("banca_autorizaciones");
        b.HasKey(r => r.State);
        b.Property(r => r.State).HasColumnName("state").HasMaxLength(64);
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.Banco).HasColumnName("banco").HasMaxLength(200).IsRequired();
        b.Property(r => r.Pais).HasColumnName("pais").HasMaxLength(2).IsRequired();
        b.Property(r => r.ExpiraEn).HasColumnName("expira_en");
    }
}

public sealed class BancaConexionConfiguration : IEntityTypeConfiguration<BancaConexionRecord>
{
    public void Configure(EntityTypeBuilder<BancaConexionRecord> b)
    {
        b.ToTable("banca_conexiones");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)");
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.SessionId).HasColumnName("session_id").HasMaxLength(100).IsRequired();
        b.Property(r => r.Banco).HasColumnName("banco").HasMaxLength(200).IsRequired();
        b.Property(r => r.Pais).HasColumnName("pais").HasMaxLength(2).IsRequired();
        b.Property(r => r.ValidaHasta).HasColumnName("valida_hasta");
        b.Property(r => r.UltimaSincronizacion).HasColumnName("ultima_sincronizacion");
        b.Property(r => r.EstadoSincronizacion).HasColumnName("estado_sincronizacion").HasMaxLength(16)
            .HasDefaultValue(BancaConexionRecord.EstadoSincronizacionInactiva).IsRequired();
        b.Property(r => r.SincronizacionIniciadaEn).HasColumnName("sincronizacion_iniciada_en");
        b.Property(r => r.SincronizacionFinalizadaEn).HasColumnName("sincronizacion_finalizada_en");
        b.Property(r => r.SincronizacionNuevos).HasColumnName("sincronizacion_nuevos");
        b.Property(r => r.SincronizacionBloqueadaHasta).HasColumnName("sincronizacion_bloqueada_hasta");
        b.Property(r => r.Error).HasColumnName("error").HasMaxLength(500);
        b.Property(r => r.Caducada).HasColumnName("caducada");
        b.HasMany(r => r.Cuentas).WithOne().HasForeignKey(c => c.ConexionId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(r => r.UsuarioId).HasDatabaseName("idx_banca_conexiones_usuario");
    }
}

public sealed class BancaCuentaConfiguration : IEntityTypeConfiguration<BancaCuentaRecord>
{
    public void Configure(EntityTypeBuilder<BancaCuentaRecord> b)
    {
        b.ToTable("banca_cuentas");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)");
        b.Property(r => r.ConexionId).HasColumnName("id_conexion").HasColumnType("binary(16)");
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.AccountUid).HasColumnName("account_uid").HasMaxLength(100).IsRequired();
        b.Property(r => r.Nombre).HasColumnName("nombre").HasMaxLength(200);
        b.Property(r => r.IbanEnmascarado).HasColumnName("iban_enmascarado").HasMaxLength(50);
        b.Property(r => r.Moneda).HasColumnName("moneda").HasMaxLength(3);
        b.Property(r => r.SaldoBanco).HasColumnName("saldo_banco").HasColumnType("decimal(18,2)");
        b.Property(r => r.FechaSaldo).HasColumnName("fecha_saldo");
        b.Property(r => r.SaldoFijadoEn).HasColumnName("saldo_fijado_en");
        b.Property(r => r.ImportarDesde).HasColumnName("importar_desde");
        b.Property(r => r.CuentaKashId).HasColumnName("id_cuenta_kash").HasColumnType("binary(16)");
        b.Property(r => r.UltimaLectura).HasColumnName("ultima_lectura");
        b.HasMany<BancaMovimientoRecord>().WithOne().HasForeignKey(m => m.CuentaBancoId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(r => r.UsuarioId).HasDatabaseName("idx_banca_cuentas_usuario");
    }
}

public sealed class BancaMovimientoConfiguration : IEntityTypeConfiguration<BancaMovimientoRecord>
{
    public void Configure(EntityTypeBuilder<BancaMovimientoRecord> b)
    {
        b.ToTable("banca_movimientos");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").HasColumnType("binary(16)");
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.CuentaBancoId).HasColumnName("id_cuenta_banco").HasColumnType("binary(16)");
        b.Property(r => r.ClaveExterna).HasColumnName("clave_externa").HasMaxLength(200).IsRequired();
        b.Property(r => r.Fecha).HasColumnName("fecha");
        b.Property(r => r.Descripcion).HasColumnName("descripcion").HasMaxLength(500).IsRequired();
        b.Property(r => r.Importe).HasColumnName("importe").HasColumnType("decimal(18,2)");
        b.Property(r => r.EsGasto).HasColumnName("es_gasto");
        b.Property(r => r.Estado).HasColumnName("estado").HasMaxLength(12).IsRequired();
        b.Property(r => r.FechaLectura).HasColumnName("fecha_lectura");
        b.Property(r => r.MovimientoKashId).HasColumnName("id_movimiento_kash").HasColumnType("binary(16)");
        b.Property(r => r.AceptadoAuto).HasColumnName("aceptado_auto");
        b.Property(r => r.SinAuto).HasColumnName("sin_auto");
        b.Property(r => r.Provisional).HasColumnName("provisional");
        b.Property(r => r.Mcc).HasColumnName("mcc").HasMaxLength(4);
        b.Property(r => r.CategoriaNombre).HasColumnName("categoria_nombre").HasMaxLength(200);
        b.Property(r => r.ConceptoNombre).HasColumnName("concepto_nombre").HasMaxLength(200);
        b.Property(r => r.SinEncaje).HasColumnName("sin_encaje").HasDefaultValue(false);
        // Duplicados exactos: el mismo movimiento del banco no entra dos veces en la misma cuenta.
        b.HasIndex(r => new { r.CuentaBancoId, r.ClaveExterna }).IsUnique().HasDatabaseName("ux_banca_movimientos_cuenta_clave");
        b.HasIndex(r => new { r.UsuarioId, r.Estado }).HasDatabaseName("idx_banca_movimientos_usuario_estado");
    }
}

public sealed class BancaVerificadoConfiguration : IEntityTypeConfiguration<BancaVerificadoRecord>
{
    public void Configure(EntityTypeBuilder<BancaVerificadoRecord> b)
    {
        b.ToTable("banca_verificados");
        b.HasKey(r => r.MovimientoKashId);
        b.Property(r => r.MovimientoKashId).HasColumnName("id_movimiento_kash").HasColumnType("binary(16)").ValueGeneratedNever();
        b.Property(r => r.UsuarioId).HasColumnName("id_usuario").HasColumnType("binary(16)");
        b.Property(r => r.Fecha).HasColumnName("fecha");
        b.HasIndex(r => r.UsuarioId).HasDatabaseName("idx_banca_verificados_usuario");
    }
}

public sealed class DataProtectionKeyConfiguration : IEntityTypeConfiguration<DataProtectionKeyRecord>
{
    public void Configure(EntityTypeBuilder<DataProtectionKeyRecord> b)
    {
        b.ToTable("data_protection_keys");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id");
        b.Property(r => r.FriendlyName).HasColumnName("friendly_name").HasMaxLength(200);
        b.Property(r => r.Xml).HasColumnName("xml").HasColumnType("text").IsRequired();
    }
}
