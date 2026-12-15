using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Logistics.Core.Migrations
{
    /// <inheritdoc />
    public partial class P02ShipmentIntake : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "source_connections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_source_connections", x => x.Id);
                    table.UniqueConstraint("AK_source_connections_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.ForeignKey(
                        name: "FK_source_connections_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipment_imports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FileName = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: true),
                    FileSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedByUserName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RowCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedCount = table.Column<int>(type: "integer", nullable: false),
                    RevisedCount = table.Column<int>(type: "integer", nullable: false),
                    ReplayCount = table.Column<int>(type: "integer", nullable: false),
                    ConflictCount = table.Column<int>(type: "integer", nullable: false),
                    HeldCount = table.Column<int>(type: "integer", nullable: false),
                    MappingRequiredCount = table.Column<int>(type: "integer", nullable: false),
                    InvalidCount = table.Column<int>(type: "integer", nullable: false),
                    RejectReason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RejectDetail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shipment_imports", x => x.Id);
                    table.UniqueConstraint("AK_shipment_imports_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.ForeignKey(
                        name: "FK_shipment_imports_source_connections_ConnectionId_Organizati~",
                        columns: x => new { x.ConnectionId, x.OrganizationId },
                        principalTable: "source_connections",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalShipmentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OriginSiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    DestinationRef = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CurrentSourceRevision = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CurrentRevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    WarehouseReadyAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowTimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OriginalWindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OriginalWindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PhysicalActivityStarted = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shipments", x => x.Id);
                    table.UniqueConstraint("AK_shipments_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.ForeignKey(
                        name: "FK_shipments_sites_OriginSiteId_OrganizationId",
                        columns: x => new { x.OriginSiteId, x.OrganizationId },
                        principalTable: "sites",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_shipments_source_connections_ConnectionId_OrganizationId",
                        columns: x => new { x.ConnectionId, x.OrganizationId },
                        principalTable: "source_connections",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "unit_mappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceUnit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BaseUnit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_unit_mappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_unit_mappings_source_connections_ConnectionId_OrganizationId",
                        columns: x => new { x.ConnectionId, x.OrganizationId },
                        principalTable: "source_connections",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipment_import_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalShipmentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SourceRevision = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Rows = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ReasonsJson = table.Column<string>(type: "text", nullable: false),
                    ShipmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    RevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    OriginSiteId = table.Column<Guid>(type: "uuid", nullable: true),
                    PayloadFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OriginalImportId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewState = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReviewNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedByUserName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shipment_import_items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_shipment_import_items_shipment_imports_ImportId_Organizatio~",
                        columns: x => new { x.ImportId, x.OrganizationId },
                        principalTable: "shipment_imports",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipment_lines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ShipmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalLineId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    OriginalQuantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    Unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shipment_lines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_shipment_lines_shipments_ShipmentId_OrganizationId",
                        columns: x => new { x.ShipmentId, x.OrganizationId },
                        principalTable: "shipments",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "shipment_revisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ShipmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalShipmentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SourceRevision = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RevisionOrder = table.Column<long>(type: "bigint", nullable: false),
                    PayloadFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceMessageId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ImportId = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginSiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    DestinationRef = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WarehouseReadyAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowTimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LinesJson = table.Column<string>(type: "text", nullable: false),
                    ChangeReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ChangeSummaryJson = table.Column<string>(type: "text", nullable: false),
                    AppliedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AppliedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shipment_revisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_shipment_revisions_shipment_imports_ImportId_OrganizationId",
                        columns: x => new { x.ImportId, x.OrganizationId },
                        principalTable: "shipment_imports",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_shipment_revisions_shipments_ShipmentId_OrganizationId",
                        columns: x => new { x.ShipmentId, x.OrganizationId },
                        principalTable: "shipments",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_import_items_ImportId",
                table: "shipment_import_items",
                column: "ImportId");

            migrationBuilder.CreateIndex(
                name: "IX_shipment_import_items_ImportId_OrganizationId",
                table: "shipment_import_items",
                columns: new[] { "ImportId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_import_items_OrganizationId_Outcome_ReviewState",
                table: "shipment_import_items",
                columns: new[] { "OrganizationId", "Outcome", "ReviewState" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_imports_ConnectionId_OrganizationId",
                table: "shipment_imports",
                columns: new[] { "ConnectionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_imports_OrganizationId_SubmittedAt",
                table: "shipment_imports",
                columns: new[] { "OrganizationId", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_lines_ShipmentId_ExternalLineId",
                table: "shipment_lines",
                columns: new[] { "ShipmentId", "ExternalLineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_shipment_lines_ShipmentId_OrganizationId",
                table: "shipment_lines",
                columns: new[] { "ShipmentId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_revisions_ImportId",
                table: "shipment_revisions",
                column: "ImportId");

            migrationBuilder.CreateIndex(
                name: "IX_shipment_revisions_ImportId_OrganizationId",
                table: "shipment_revisions",
                columns: new[] { "ImportId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_revisions_ShipmentId_OrganizationId",
                table: "shipment_revisions",
                columns: new[] { "ShipmentId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_shipment_revisions_ShipmentId_RevisionOrder",
                table: "shipment_revisions",
                columns: new[] { "ShipmentId", "RevisionOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_shipments_ConnectionId_OrganizationId",
                table: "shipments",
                columns: new[] { "ConnectionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_shipments_OrganizationId_ConnectionId_ExternalShipmentId",
                table: "shipments",
                columns: new[] { "OrganizationId", "ConnectionId", "ExternalShipmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_shipments_OrganizationId_OriginSiteId_Status",
                table: "shipments",
                columns: new[] { "OrganizationId", "OriginSiteId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_shipments_OriginSiteId_OrganizationId",
                table: "shipments",
                columns: new[] { "OriginSiteId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_source_connections_OrganizationId_Code",
                table: "source_connections",
                columns: new[] { "OrganizationId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_unit_mappings_ConnectionId_OrganizationId",
                table: "unit_mappings",
                columns: new[] { "ConnectionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_unit_mappings_ConnectionId_SourceUnit",
                table: "unit_mappings",
                columns: new[] { "ConnectionId", "SourceUnit" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "shipment_import_items");

            migrationBuilder.DropTable(
                name: "shipment_lines");

            migrationBuilder.DropTable(
                name: "shipment_revisions");

            migrationBuilder.DropTable(
                name: "unit_mappings");

            migrationBuilder.DropTable(
                name: "shipment_imports");

            migrationBuilder.DropTable(
                name: "shipments");

            migrationBuilder.DropTable(
                name: "source_connections");
        }
    }
}
