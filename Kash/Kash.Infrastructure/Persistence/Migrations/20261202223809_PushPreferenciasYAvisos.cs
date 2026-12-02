using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PushPreferenciasYAvisos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "push_avisos_enviados",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    clave = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    fecha = table.Column<DateTime>(type: "datetime(6)", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP(6)")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_push_avisos_enviados", x => x.id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "push_preferencias",
                columns: table => new
                {
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    banco = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    presupuesto = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    programados = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    resumen = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    fecha_actualizacion = table.Column<DateTime>(type: "datetime(6)", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP(6)")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_push_preferencias", x => x.id_usuario);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "idx_push_avisos_fecha",
                table: "push_avisos_enviados",
                column: "fecha");

            migrationBuilder.CreateIndex(
                name: "IX_push_avisos_enviados_id",
                table: "push_avisos_enviados",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_push_avisos_usuario_clave",
                table: "push_avisos_enviados",
                columns: new[] { "id_usuario", "clave" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "push_avisos_enviados");

            migrationBuilder.DropTable(
                name: "push_preferencias");
        }
    }
}
