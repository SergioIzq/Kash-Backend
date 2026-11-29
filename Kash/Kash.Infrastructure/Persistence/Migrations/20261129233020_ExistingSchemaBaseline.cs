using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kash.Infrastructure.Persistence.Migrations;

public partial class ExistingSchemaBaseline : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("La migración baseline registra un esquema existente y no se puede revertir.");
    }
}
