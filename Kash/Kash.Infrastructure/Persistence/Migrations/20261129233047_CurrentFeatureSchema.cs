using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CurrentFeatureSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                CREATE TABLE IF NOT EXISTS presupuestos_categoria (
                    id BINARY(16) NOT NULL,
                    id_categoria BINARY(16) NOT NULL,
                    importe_mensual DECIMAL(18,2) NOT NULL,
                    id_usuario BINARY(16) NOT NULL,
                    fecha_creacion DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
                    PRIMARY KEY (id),
                    UNIQUE KEY ux_presupuestos_categoria_usuario_categoria (id_usuario, id_categoria),
                    KEY idx_presupuestos_categoria_categoria (id_categoria)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

                CREATE TABLE IF NOT EXISTS movimientos_extra (
                    id_movimiento BINARY(16) NOT NULL,
                    tipo VARCHAR(10) NOT NULL,
                    id_usuario BINARY(16) NOT NULL,
                    etiquetas VARCHAR(300) NULL,
                    adjunto_url VARCHAR(500) NULL,
                    id_persona BINARY(16) NULL,
                    importe_persona DECIMAL(18,2) NULL,
                    liquidado TINYINT(1) NOT NULL DEFAULT 0,
                    id_ingreso_reembolso BINARY(16) NULL,
                    fecha_actualizacion DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
                    PRIMARY KEY (id_movimiento, tipo),
                    KEY idx_movimientos_extra_usuario_tipo (id_usuario, tipo),
                    KEY idx_movimientos_extra_persona (id_usuario, id_persona, liquidado)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

                CREATE TABLE IF NOT EXISTS objetivos_ahorro (
                    id BINARY(16) NOT NULL,
                    id_usuario BINARY(16) NOT NULL,
                    nombre VARCHAR(100) NOT NULL,
                    importe_objetivo DECIMAL(18,2) NOT NULL,
                    importe_ahorrado DECIMAL(18,2) NOT NULL DEFAULT 0,
                    fecha_limite DATE NULL,
                    fecha_creacion DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
                    PRIMARY KEY (id),
                    KEY idx_objetivos_ahorro_usuario (id_usuario)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");

            migrationBuilder.Sql(@"
                SET @add_reembolso_column = IF(
                    (SELECT COUNT(*)
                     FROM information_schema.columns
                     WHERE table_schema = DATABASE()
                       AND table_name = 'movimientos_extra'
                       AND column_name = 'id_ingreso_reembolso') = 0,
                    'ALTER TABLE movimientos_extra ADD COLUMN id_ingreso_reembolso BINARY(16) NULL AFTER liquidado',
                    'SELECT 1');
                PREPARE add_reembolso_column_stmt FROM @add_reembolso_column;
                EXECUTE add_reembolso_column_stmt;
                DEALLOCATE PREPARE add_reembolso_column_stmt;", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Esta migración conserva datos de tablas existentes y no se puede revertir automáticamente.");
        }
    }
}
