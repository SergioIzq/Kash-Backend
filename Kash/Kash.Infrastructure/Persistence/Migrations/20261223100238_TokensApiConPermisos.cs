using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TokensApiConPermisos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "usuario_api_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    id_usuario = table.Column<Guid>(type: "binary(16)", nullable: false),
                    nombre = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    permiso = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    fecha_creacion = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usuario_api_tokens", x => x.id);
                    table.ForeignKey(
                        name: "FK_usuario_api_tokens_usuarios_id_usuario",
                        column: x => x.id_usuario,
                        principalTable: "usuarios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "idx_usuario_api_tokens_hash",
                table: "usuario_api_tokens",
                column: "hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_usuario_api_tokens_id",
                table: "usuario_api_tokens",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_usuario_api_tokens_id_usuario",
                table: "usuario_api_tokens",
                column: "id_usuario");

            // El token que ya usaba cada usuario (el del Atajo de iPhone) sigue valiendo. Se copia antes de borrar
            // las columnas: MySQL confirma cada DDL por separado y no se podría deshacer.
            migrationBuilder.Sql(@"
                INSERT INTO usuario_api_tokens (id, id_usuario, nombre, permiso, hash, fecha_creacion)
                SELECT UUID_TO_BIN(UUID()), id, 'Atajo de iPhone', 'total', api_token_hash, COALESCE(api_token_created_at, UTC_TIMESTAMP(6))
                FROM usuarios
                WHERE api_token_hash IS NOT NULL;");

            migrationBuilder.DropIndex(
                name: "idx_usuario_api_token_hash",
                table: "usuarios");

            migrationBuilder.DropColumn(
                name: "api_token_created_at",
                table: "usuarios");

            migrationBuilder.DropColumn(
                name: "api_token_hash",
                table: "usuarios");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "api_token_created_at",
                table: "usuarios",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "api_token_hash",
                table: "usuarios",
                type: "varchar(64)",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "idx_usuario_api_token_hash",
                table: "usuarios",
                column: "api_token_hash",
                unique: true);

            // Solo cabe un token por usuario: el de acceso total más antiguo. Los limitados no se restauran, porque
            // la versión anterior les daría acceso total.
            migrationBuilder.Sql(@"
                UPDATE usuarios u
                JOIN (
                    SELECT id_usuario, hash, fecha_creacion,
                           ROW_NUMBER() OVER (PARTITION BY id_usuario ORDER BY fecha_creacion, id) AS orden
                    FROM usuario_api_tokens
                    WHERE permiso = 'total'
                ) t ON t.id_usuario = u.id AND t.orden = 1
                SET u.api_token_hash = t.hash, u.api_token_created_at = t.fecha_creacion;");

            migrationBuilder.DropTable(
                name: "usuario_api_tokens");
        }
    }
}
