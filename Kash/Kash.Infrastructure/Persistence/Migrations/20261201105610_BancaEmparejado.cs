using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BancaEmparejado : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "id_movimiento_kash",
                table: "banca_movimientos",
                type: "binary(16)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "importar_desde",
                table: "banca_cuentas",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "id_movimiento_kash",
                table: "banca_movimientos");

            migrationBuilder.DropColumn(
                name: "importar_desde",
                table: "banca_cuentas");
        }
    }
}
