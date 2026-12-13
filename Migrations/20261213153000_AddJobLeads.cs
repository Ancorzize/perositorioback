using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PortafolioApi.Migrations;

public partial class AddJobLeads : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "job_leads",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                title = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                company = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                job_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                contact_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                match_score = table.Column<int>(type: "integer", nullable: false),
                summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                draft_subject = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                draft_email_body = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                sent_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_job_leads", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_job_leads_external_id",
            table: "job_leads",
            column: "external_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_job_leads_status",
            table: "job_leads",
            column: "status");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "job_leads");
    }
}
