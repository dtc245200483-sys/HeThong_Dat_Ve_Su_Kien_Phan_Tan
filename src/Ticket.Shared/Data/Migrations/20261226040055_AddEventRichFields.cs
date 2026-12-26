using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ticket.Shared.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEventRichFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImageUrl",
                table: "Events",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsOpen",
                table: "Events",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateIndex(
                name: "IX_Events_Category",
                table: "Events",
                column: "Category");

            migrationBuilder.CreateIndex(
                name: "IX_Events_EventDate",
                table: "Events",
                column: "EventDate");

            migrationBuilder.CreateIndex(
                name: "IX_Events_IsOpen",
                table: "Events",
                column: "IsOpen");

            migrationBuilder.Sql("""
                UPDATE [Events] SET [ImageUrl] = N'/images/events/tech-summit.jpg' WHERE [Id] = '22222222-2222-2222-2222-222222222201' AND ([ImageUrl] IS NULL OR [ImageUrl] = N'');
                UPDATE [Events] SET [ImageUrl] = N'/images/events/acoustic-night.jpg' WHERE [Id] = '22222222-2222-2222-2222-222222222202' AND ([ImageUrl] IS NULL OR [ImageUrl] = N'');
                UPDATE [Events] SET [ImageUrl] = N'/images/events/workshop-dev.jpg' WHERE [Id] = '22222222-2222-2222-2222-222222222203' AND ([ImageUrl] IS NULL OR [ImageUrl] = N'');
                UPDATE [Events] SET [Venue] = N'Hội trường A1 - ĐH CNTT & TT, Thái Nguyên' WHERE [Id] = '22222222-2222-2222-2222-222222222203' AND [Venue] = N'Hội trường A1 - ĐH CNTT & TT';
                UPDATE [Events] SET [ImageUrl] = N'/images/events/concert-stage.jpg' WHERE [Id] = '22222222-2222-2222-2222-222222222204' AND ([ImageUrl] IS NULL OR [ImageUrl] = N'');
                UPDATE [Events] SET [ImageUrl] = N'/images/events/ai-robotics.jpg' WHERE [Id] = '22222222-2222-2222-2222-222222222205' AND ([ImageUrl] IS NULL OR [ImageUrl] = N'');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Events_Category",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_Events_EventDate",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_Events_IsOpen",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ImageUrl",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "IsOpen",
                table: "Events");
        }
    }
}
