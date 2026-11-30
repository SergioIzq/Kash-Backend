using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BancaSincronizacionEnSegundoPlano : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "estado_sincronizacion",
                table: "banca_conexiones",
                type: "varchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "inactiva")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "sincronizacion_finalizada_en",
                table: "banca_conexiones",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "sincronizacion_iniciada_en",
                table: "banca_conexiones",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "sincronizacion_nuevos",
                table: "banca_conexiones",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "estado_sincronizacion",
                table: "banca_conexiones");

            migrationBuilder.DropColumn(
                name: "sincronizacion_finalizada_en",
                table: "banca_conexiones");

            migrationBuilder.DropColumn(
                name: "sincronizacion_iniciada_en",
                table: "banca_conexiones");

            migrationBuilder.DropColumn(
                name: "sincronizacion_nuevos",
                table: "banca_conexiones");
        }
    }
}
