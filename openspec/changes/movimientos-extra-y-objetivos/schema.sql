-- REFERENCIA HISTORICA. No ejecutar manualmente.
-- El esquema de movimientos_extra y objetivos_ahorro se aplica con las migraciones EF Core
-- de Kash.Infrastructure/Persistence/Migrations sobre ConnectionStrings:DefaultConnection.
-- Se conserva este archivo como parte del historial del cambio OpenSpec.

CREATE TABLE IF NOT EXISTS movimientos_extra (
    id_movimiento       BINARY(16)    NOT NULL,
    tipo                VARCHAR(10)   NOT NULL,           -- 'gasto' | 'ingreso'
    id_usuario          BINARY(16)    NOT NULL,
    etiquetas           VARCHAR(300)  NULL,               -- separadas por coma, en minúsculas
    adjunto_url         VARCHAR(500)  NULL,               -- foto/PDF del ticket
    id_persona          BINARY(16)    NULL,               -- gasto compartido: quién debe su parte
    importe_persona     DECIMAL(18,2) NULL,
    liquidado           TINYINT(1)    NOT NULL DEFAULT 0,
    id_ingreso_reembolso BINARY(16)   NULL,               -- evita liquidaciones duplicadas
    fecha_actualizacion DATETIME      NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (id_movimiento, tipo),
    KEY idx_movimientos_extra_usuario_tipo (id_usuario, tipo),
    KEY idx_movimientos_extra_persona (id_usuario, id_persona, liquidado)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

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
DEALLOCATE PREPARE add_reembolso_column_stmt;

CREATE TABLE IF NOT EXISTS objetivos_ahorro (
    id               BINARY(16)    NOT NULL,
    id_usuario       BINARY(16)    NOT NULL,
    nombre           VARCHAR(100)  NOT NULL,
    importe_objetivo DECIMAL(18,2) NOT NULL,
    importe_ahorrado DECIMAL(18,2) NOT NULL DEFAULT 0,
    fecha_limite     DATE          NULL,
    fecha_creacion   DATETIME      NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (id),
    KEY idx_objetivos_ahorro_usuario (id_usuario)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
