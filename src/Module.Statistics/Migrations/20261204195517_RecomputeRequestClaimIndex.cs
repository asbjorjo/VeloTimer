using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeloTime.Module.Statistics.Migrations
{
    /// <inheritdoc />
    public partial class RecomputeRequestClaimIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "claim_priority",
                schema: "statistics",
                table: "recompute_request",
                type: "smallint",
                nullable: false,
                computedColumnSql: "CASE reason WHEN 'Passing' THEN 0 WHEN 'Replay' THEN 2 ELSE 1 END",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_recompute_request_claim",
                schema: "statistics",
                table: "recompute_request",
                columns: new[] { "claim_priority", "id" },
                filter: "transponder_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_recompute_request_claim",
                schema: "statistics",
                table: "recompute_request");

            migrationBuilder.DropColumn(
                name: "claim_priority",
                schema: "statistics",
                table: "recompute_request");
        }
    }
}
