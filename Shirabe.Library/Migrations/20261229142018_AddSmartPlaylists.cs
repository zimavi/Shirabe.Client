using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shirabe.Library.Migrations
{
    /// <inheritdoc />
    public partial class AddSmartPlaylists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Rules",
                table: "Playlists",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SmartPlaylistChoices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlaylistId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecordingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IsPinned = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChosenUtcTicks = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmartPlaylistChoices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmartPlaylistChoices_Playlists_PlaylistId",
                        column: x => x.PlaylistId,
                        principalTable: "Playlists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SmartPlaylistChoices_Recordings_RecordingId",
                        column: x => x.RecordingId,
                        principalTable: "Recordings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SmartPlaylistChoices_PlaylistId_RecordingId",
                table: "SmartPlaylistChoices",
                columns: new[] { "PlaylistId", "RecordingId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SmartPlaylistChoices_RecordingId",
                table: "SmartPlaylistChoices",
                column: "RecordingId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SmartPlaylistChoices");

            migrationBuilder.DropColumn(
                name: "Rules",
                table: "Playlists");
        }
    }
}
