using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jellyfin.Database.Providers.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ReplacePostProcessingJobsOrderIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PostProcessingJobs_State_Priority_DateCreated",
                table: "PostProcessingJobs");

            migrationBuilder.CreateIndex(
                name: "IX_PostProcessingJobs_Priority_DateCreated",
                table: "PostProcessingJobs",
                columns: new[] { "Priority", "DateCreated" },
                descending: new[] { true, false },
                filter: "\"State\" <> 4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PostProcessingJobs_Priority_DateCreated",
                table: "PostProcessingJobs");

            migrationBuilder.CreateIndex(
                name: "IX_PostProcessingJobs_State_Priority_DateCreated",
                table: "PostProcessingJobs",
                columns: new[] { "State", "Priority", "DateCreated" });
        }
    }
}
