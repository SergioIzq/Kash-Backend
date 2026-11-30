using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BancaEnableBanking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "banca_autorizaciones",
                columns: table => new
                {
                    state = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    banco = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    pais = table.Column<string>(type: "varchar(2)", maxLength: 2, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    expira_en = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_banca_autorizaciones", x => x.state);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "banca_conexiones",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    session_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    banco = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    pais = table.Column<string>(type: "varchar(2)", maxLength: 2, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    valida_hasta = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ultima_sincronizacion = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    error = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    caducada = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_banca_conexiones", x => x.id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "banca_configuracion",
                columns: table => new
                {
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    application_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    nombre_aplicacion = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    clave_privada_cifrada = table.Column<string>(type: "text", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    fecha_actualizacion = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_banca_configuracion", x => x.id_usuario);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "data_protection_keys",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    friendly_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    xml = table.Column<string>(type: "text", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_data_protection_keys", x => x.id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "banca_cuentas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_conexion = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    account_uid = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    nombre = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    iban_enmascarado = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    moneda = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    saldo_banco = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                    fecha_saldo = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    id_cuenta_kash = table.Column<Guid>(type: "binary(16)", nullable: true),
                    ultima_lectura = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_banca_cuentas", x => x.id);
                    table.ForeignKey(
                        name: "FK_banca_cuentas_banca_conexiones_id_conexion",
                        column: x => x.id_conexion,
                        principalTable: "banca_conexiones",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "banca_movimientos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_cuenta_banco = table.Column<Guid>(type: "binary(16)", nullable: false),
                    clave_externa = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    fecha = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    descripcion = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    importe = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    es_gasto = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    estado = table.Column<string>(type: "varchar(12)", maxLength: 12, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    fecha_lectura = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_banca_movimientos", x => x.id);
                    table.ForeignKey(
                        name: "FK_banca_movimientos_banca_cuentas_id_cuenta_banco",
                        column: x => x.id_cuenta_banco,
                        principalTable: "banca_cuentas",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "idx_banca_conexiones_usuario",
                table: "banca_conexiones",
                column: "id_usuario");

            migrationBuilder.CreateIndex(
                name: "IX_banca_conexiones_id",
                table: "banca_conexiones",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_banca_cuentas_usuario",
                table: "banca_cuentas",
                column: "id_usuario");

            migrationBuilder.CreateIndex(
                name: "IX_banca_cuentas_id",
                table: "banca_cuentas",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_banca_cuentas_id_conexion",
                table: "banca_cuentas",
                column: "id_conexion");

            migrationBuilder.CreateIndex(
                name: "idx_banca_movimientos_usuario_estado",
                table: "banca_movimientos",
                columns: new[] { "id_usuario", "estado" });

            migrationBuilder.CreateIndex(
                name: "IX_banca_movimientos_id",
                table: "banca_movimientos",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_banca_movimientos_cuenta_clave",
                table: "banca_movimientos",
                columns: new[] { "id_cuenta_banco", "clave_externa" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_data_protection_keys_id",
                table: "data_protection_keys",
                column: "id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "banca_autorizaciones");

            migrationBuilder.DropTable(
                name: "banca_configuracion");

            migrationBuilder.DropTable(
                name: "banca_movimientos");

            migrationBuilder.DropTable(
                name: "data_protection_keys");

            migrationBuilder.DropTable(
                name: "banca_cuentas");

            migrationBuilder.DropTable(
                name: "banca_conexiones");
        }
    }
}
