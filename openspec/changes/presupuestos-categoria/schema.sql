-- REFERENCIA HISTORICA. No ejecutar manualmente.
-- presupuestos_categoria se aplica con las migraciones EF Core de
-- Kash.Infrastructure/Persistence/Migrations sobre ConnectionStrings:DefaultConnection.

CREATE TABLE IF NOT EXISTS presupuestos_categoria (
    id              BINARY(16)     NOT NULL,
    id_categoria    BINARY(16)     NOT NULL,
    importe_mensual DECIMAL(18,2)  NOT NULL,
    id_usuario      BINARY(16)     NOT NULL,
    fecha_creacion  DATETIME       NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (id),
    UNIQUE KEY ux_presupuestos_categoria_usuario_categoria (id_usuario, id_categoria),
    KEY idx_presupuestos_categoria_categoria (id_categoria)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
