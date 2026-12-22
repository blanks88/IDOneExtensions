using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.FiscalInventory.Host.Migrations.FiscalInventory
{
    /// <inheritdoc />
    public partial class InitialFiscalInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FiscalInventory_InboxMessages",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Consumer = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FiscalInventory_InboxMessages", x => new { x.MessageId, x.Consumer });
                });

            migrationBuilder.CreateTable(
                name: "FiscalInventory_InventoryBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    State = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RequestId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ExpectedCount = table.Column<int>(type: "integer", nullable: true),
                    PackageList = table.Column<string>(type: "text", maxLength: 2147483647, nullable: true),
                    Diagnostic = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    TopTenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FiscalInventory_InventoryBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FiscalInventory_InventoryPackages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    PackageId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Zip = table.Column<byte[]>(type: "bytea", nullable: false),
                    TopTenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FiscalInventory_InventoryPackages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FiscalInventory_OutboxMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    EventVersion = table.Column<int>(type: "integer", nullable: false),
                    Payload = table.Column<string>(type: "text", maxLength: -1, nullable: false),
                    AggregateId = table.Column<Guid>(type: "uuid", nullable: false),
                    AggregateVersion = table.Column<long>(type: "bigint", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CausationId = table.Column<Guid>(type: "uuid", nullable: true),
                    TraceParent = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    DeadLetteredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FiscalInventory_OutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FiscalInventory_InboxMessages_ProcessedAt",
                table: "FiscalInventory_InboxMessages",
                column: "ProcessedAt");

            migrationBuilder.CreateIndex(
                name: "IX_FiscalInventory_InventoryBatches_TenantId_BatchKey",
                table: "FiscalInventory_InventoryBatches",
                columns: new[] { "TenantId", "BatchKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FiscalInventory_InventoryBatches_TopTenantId",
                table: "FiscalInventory_InventoryBatches",
                column: "TopTenantId");

            migrationBuilder.CreateIndex(
                name: "IX_FiscalInventory_InventoryPackages_TenantId_BatchId_PackageId",
                table: "FiscalInventory_InventoryPackages",
                columns: new[] { "TenantId", "BatchId", "PackageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FiscalInventory_InventoryPackages_TopTenantId",
                table: "FiscalInventory_InventoryPackages",
                column: "TopTenantId");

            migrationBuilder.CreateIndex(
                name: "IX_FiscalInventory_OutboxMessages_DeadLetteredAt_OccurredAt",
                table: "FiscalInventory_OutboxMessages",
                columns: new[] { "DeadLetteredAt", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FiscalInventory_InboxMessages");

            migrationBuilder.DropTable(
                name: "FiscalInventory_InventoryBatches");

            migrationBuilder.DropTable(
                name: "FiscalInventory_InventoryPackages");

            migrationBuilder.DropTable(
                name: "FiscalInventory_OutboxMessages");
        }
    }
}
