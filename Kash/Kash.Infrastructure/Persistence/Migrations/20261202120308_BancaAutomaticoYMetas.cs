using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BancaAutomaticoYMetas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "id_cuenta",
                table: "objetivos_ahorro",
                type: "binary(16)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "aceptado_auto",
                table: "banca_movimientos",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "provisional",
                table: "banca_movimientos",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "sin_auto",
                table: "banca_movimientos",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "auto_aceptar",
                table: "banca_configuracion",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "id_cuenta",
                table: "objetivos_ahorro");

            migrationBuilder.DropColumn(
                name: "aceptado_auto",
                table: "banca_movimientos");

            migrationBuilder.DropColumn(
                name: "provisional",
                table: "banca_movimientos");

            migrationBuilder.DropColumn(
                name: "sin_auto",
                table: "banca_movimientos");

            migrationBuilder.DropColumn(
                name: "auto_aceptar",
                table: "banca_configuracion");
        }
    }
}
