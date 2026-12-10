using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProgramadosEsperadosBanco : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "huella",
                table: "traspasos_programados",
                type: "varchar(200)",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "importe_variable",
                table: "traspasos_programados",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "margen_importe",
                table: "traspasos_programados",
                type: "decimal(5,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "huella",
                table: "ingresos_programados",
                type: "varchar(200)",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "importe_variable",
                table: "ingresos_programados",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "margen_importe",
                table: "ingresos_programados",
                type: "decimal(5,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "huella",
                table: "gastos_programados",
                type: "varchar(200)",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "importe_variable",
                table: "gastos_programados",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "margen_importe",
                table: "gastos_programados",
                type: "decimal(5,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "sin_encaje",
                table: "banca_movimientos",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "programado_ocurrencias",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    tipo_programado = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    id_programado = table.Column<Guid>(type: "binary(16)", nullable: false),
                    fecha_prevista = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ventana_desde = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ventana_hasta = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    estado = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    id_movimiento_kash = table.Column<Guid>(type: "binary(16)", nullable: true),
                    id_banca_movimiento = table.Column<Guid>(type: "binary(16)", nullable: true),
                    fecha_actualizacion = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_programado_ocurrencias", x => x.id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "idx_programado_ocurrencias_banca_movimiento",
                table: "programado_ocurrencias",
                column: "id_banca_movimiento");

            migrationBuilder.CreateIndex(
                name: "idx_programado_ocurrencias_usuario_estado",
                table: "programado_ocurrencias",
                columns: new[] { "id_usuario", "estado" });

            migrationBuilder.CreateIndex(
                name: "IX_programado_ocurrencias_id",
                table: "programado_ocurrencias",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_programado_ocurrencias_programado_fecha",
                table: "programado_ocurrencias",
                columns: new[] { "tipo_programado", "id_programado", "fecha_prevista" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "programado_ocurrencias");

            migrationBuilder.DropColumn(
                name: "huella",
                table: "traspasos_programados");

            migrationBuilder.DropColumn(
                name: "importe_variable",
                table: "traspasos_programados");

            migrationBuilder.DropColumn(
                name: "margen_importe",
                table: "traspasos_programados");

            migrationBuilder.DropColumn(
                name: "huella",
                table: "ingresos_programados");

            migrationBuilder.DropColumn(
                name: "importe_variable",
                table: "ingresos_programados");

            migrationBuilder.DropColumn(
                name: "margen_importe",
                table: "ingresos_programados");

            migrationBuilder.DropColumn(
                name: "huella",
                table: "gastos_programados");

            migrationBuilder.DropColumn(
                name: "importe_variable",
                table: "gastos_programados");

            migrationBuilder.DropColumn(
                name: "margen_importe",
                table: "gastos_programados");

            migrationBuilder.DropColumn(
                name: "sin_encaje",
                table: "banca_movimientos");
        }
    }
}
