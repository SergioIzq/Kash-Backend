using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NotificacionesEstado : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notificaciones_estado",
                columns: table => new
                {
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    clave = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    leida = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    descartada = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    fecha_actualizacion = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notificaciones_estado", x => new { x.id_usuario, x.clave });
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "idx_notificaciones_estado_fecha",
                table: "notificaciones_estado",
                column: "fecha_actualizacion");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notificaciones_estado");
        }
    }
}
