using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ticket.Shared.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDemoWalletAndMigrateLegacyHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ;WITH HeldStock AS (
                    SELECT [EventId], SUM(CAST([Quantity] AS bigint)) AS [HeldQuantity]
                    FROM [Bookings]
                    WHERE [Status] = N'AwaitingPayment'
                    GROUP BY [EventId]
                )
                UPDATE e
                SET e.[AvailableTickets] = CASE
                    WHEN CAST(e.[AvailableTickets] AS bigint) + h.[HeldQuantity] > CAST(e.[TotalTickets] AS bigint)
                        THEN e.[TotalTickets]
                    ELSE CAST(CAST(e.[AvailableTickets] AS bigint) + h.[HeldQuantity] AS int)
                END
                FROM [Events] e
                INNER JOIN HeldStock h ON e.[Id] = h.[EventId];

                UPDATE [Bookings]
                SET [Status] = N'Cancelled',
                    [CancelledAt] = COALESCE([CancelledAt], SYSDATETIMEOFFSET()),
                    [ProcessedAt] = COALESCE([ProcessedAt], SYSDATETIMEOFFSET()),
                    [RejectionReason] = COALESCE([RejectionReason], N'Chuyển đổi hệ thống từ giữ chỗ QR sang Ví số dư demo; vé giữ đã được hoàn về kho.')
                WHERE [Status] = N'AwaitingPayment';

                UPDATE [Bookings]
                SET [Status] = N'Cancelled',
                    [CancelledAt] = COALESCE([CancelledAt], SYSDATETIMEOFFSET()),
                    [ProcessedAt] = COALESCE([ProcessedAt], SYSDATETIMEOFFSET()),
                    [RejectionReason] = CASE
                        WHEN [Status] = N'RefundRequired' THEN COALESCE([RejectionReason], N'Chuyển đổi từ trạng thái cần hoàn tiền sang Ví số dư demo (đơn demo cũ).')
                        ELSE COALESCE([RejectionReason], N'Đơn hết hạn thanh toán QR trước đây, đã đóng khi chuyển sang Ví số dư demo.')
                    END
                WHERE [Status] IN (N'Expired', N'RefundRequired');

                UPDATE p
                SET p.[IsVoided] = 1
                FROM [TicketPasses] p
                INNER JOIN [Bookings] b ON p.[BookingId] = b.[Id]
                WHERE b.[Status] IN (N'Cancelled', N'Rejected') AND p.[IsVoided] = 0;
                """);

            migrationBuilder.DropTable(
                name: "PaymentTransactions");

            migrationBuilder.DropIndex(
                name: "IX_Bookings_PaymentCode",
                table: "Bookings");

            migrationBuilder.DropIndex(
                name: "IX_Bookings_Status_PaymentExpiresAt",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "PaymentCode",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "PaymentExpiresAt",
                table: "Bookings");

            migrationBuilder.AddColumn<decimal>(
                name: "WalletBalance",
                table: "Users",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "WalletTopUps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TopUpCode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletTopUps", x => x.Id);
                    table.CheckConstraint("CK_WalletTopUps_Amount_Positive", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_WalletTopUps_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WalletTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TopUpCode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BalanceBefore = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletTransactions", x => x.Id);
                    table.CheckConstraint("CK_WalletTransactions_Amount_Positive", "[Amount] > 0");
                    table.CheckConstraint("CK_WalletTransactions_Balances_NonNegative", "[BalanceBefore] >= 0 AND [BalanceAfter] >= 0");
                    table.ForeignKey(
                        name: "FK_WalletTransactions_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_WalletTransactions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_WalletBalance_NonNegative",
                table: "Users",
                sql: "[WalletBalance] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTopUps_TopUpCode",
                table: "WalletTopUps",
                column: "TopUpCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletTopUps_UserId_CreatedAt",
                table: "WalletTopUps",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_BookingId",
                table: "WalletTransactions",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_BookingId_Type",
                table: "WalletTransactions",
                columns: new[] { "BookingId", "Type" },
                unique: true,
                filter: "[BookingId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_TopUpCode",
                table: "WalletTransactions",
                column: "TopUpCode",
                unique: true,
                filter: "[TopUpCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_UserId_CreatedAt",
                table: "WalletTransactions",
                columns: new[] { "UserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WalletTopUps");

            migrationBuilder.DropTable(
                name: "WalletTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_WalletBalance_NonNegative",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "WalletBalance",
                table: "Users");

            migrationBuilder.AddColumn<string>(
                name: "PaymentCode",
                table: "Bookings",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PaymentExpiresAt",
                table: "Bookings",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PaymentTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpectedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ExternalTransactionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    PaidAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PaymentCode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResolvedNote = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentTransactions_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_PaymentCode",
                table: "Bookings",
                column: "PaymentCode",
                unique: true,
                filter: "[PaymentCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_Status_PaymentExpiresAt",
                table: "Bookings",
                columns: new[] { "Status", "PaymentExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_BookingId",
                table: "PaymentTransactions",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_ExternalTransactionId",
                table: "PaymentTransactions",
                column: "ExternalTransactionId",
                unique: true,
                filter: "[ExternalTransactionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_PaymentCode",
                table: "PaymentTransactions",
                column: "PaymentCode");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_ReceivedAt",
                table: "PaymentTransactions",
                column: "ReceivedAt");
        }
    }
}
