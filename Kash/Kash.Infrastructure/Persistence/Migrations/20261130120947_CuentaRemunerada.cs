using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CuentaRemunerada : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "interes_anual",
                table: "ingresos_programados",
                type: "decimal(5,2)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "interes_anual",
                table: "ingresos_programados");
        }
    }
}
