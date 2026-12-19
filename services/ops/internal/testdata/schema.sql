CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
CREATE TABLE "Crews" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Crews" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "SkillsCsv" TEXT NOT NULL,
    "DepotLatitude" REAL NOT NULL,
    "DepotLongitude" REAL NOT NULL,
    "ShiftMinutes" INTEGER NOT NULL,
    "Active" INTEGER NOT NULL
);

CREATE TABLE "Parks" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Parks" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "District" TEXT NOT NULL,
    "AreaAcres" REAL NOT NULL,
    "BoundaryJson" TEXT NOT NULL
);

CREATE TABLE "StaffUsers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_StaffUsers" PRIMARY KEY AUTOINCREMENT,
    "Username" TEXT NOT NULL,
    "DisplayName" TEXT NOT NULL,
    "PasswordHash" TEXT NOT NULL,
    "Role" TEXT NOT NULL,
    "CrewId" INTEGER NULL,
    "Active" INTEGER NOT NULL,
    CONSTRAINT "FK_StaffUsers_Crews_CrewId" FOREIGN KEY ("CrewId") REFERENCES "Crews" ("Id") ON DELETE SET NULL
);

CREATE TABLE "ServiceRequests" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ServiceRequests" PRIMARY KEY,
    "TrackingCode" TEXT NOT NULL,
    "Category" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "Latitude" REAL NOT NULL,
    "Longitude" REAL NOT NULL,
    "IsSafetyHazard" INTEGER NOT NULL,
    "ReporterContact" TEXT NULL,
    "ParkId" INTEGER NULL,
    "Status" TEXT NOT NULL,
    "PriorityScore" INTEGER NOT NULL,
    "ReportCount" INTEGER NOT NULL,
    "DuplicateOfId" TEXT NULL,
    "AssignedCrewId" INTEGER NULL,
    "ResolutionNotes" TEXT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "UpdatedAtUtc" TEXT NOT NULL,
    "SlaDueAtUtc" TEXT NOT NULL,
    "ResolvedAtUtc" TEXT NULL,
    "SlaBreached" INTEGER NOT NULL,
    "ConcurrencyStamp" TEXT NOT NULL,
    CONSTRAINT "FK_ServiceRequests_Crews_AssignedCrewId" FOREIGN KEY ("AssignedCrewId") REFERENCES "Crews" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_Parks_ParkId" FOREIGN KEY ("ParkId") REFERENCES "Parks" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_ServiceRequests_DuplicateOfId" FOREIGN KEY ("DuplicateOfId") REFERENCES "ServiceRequests" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "RequestEvents" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_RequestEvents" PRIMARY KEY AUTOINCREMENT,
    "ServiceRequestId" TEXT NOT NULL,
    "Type" TEXT NOT NULL,
    "FromStatus" TEXT NULL,
    "ToStatus" TEXT NULL,
    "Actor" TEXT NOT NULL,
    "Note" TEXT NULL,
    "AtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_RequestEvents_ServiceRequests_ServiceRequestId" FOREIGN KEY ("ServiceRequestId") REFERENCES "ServiceRequests" ("Id") ON DELETE CASCADE
);

CREATE UNIQUE INDEX "IX_Parks_Name" ON "Parks" ("Name");

CREATE INDEX "IX_RequestEvents_ServiceRequestId_AtUtc" ON "RequestEvents" ("ServiceRequestId", "AtUtc");

CREATE INDEX "IX_ServiceRequests_AssignedCrewId" ON "ServiceRequests" ("AssignedCrewId");

CREATE INDEX "IX_ServiceRequests_Category_Status_Latitude_Longitude" ON "ServiceRequests" ("Category", "Status", "Latitude", "Longitude");

CREATE INDEX "IX_ServiceRequests_DuplicateOfId" ON "ServiceRequests" ("DuplicateOfId");

CREATE INDEX "IX_ServiceRequests_ParkId" ON "ServiceRequests" ("ParkId");

CREATE INDEX "IX_ServiceRequests_Status_PriorityScore" ON "ServiceRequests" ("Status", "PriorityScore");

CREATE INDEX "IX_ServiceRequests_Status_SlaDueAtUtc" ON "ServiceRequests" ("Status", "SlaDueAtUtc");

CREATE UNIQUE INDEX "IX_ServiceRequests_TrackingCode" ON "ServiceRequests" ("TrackingCode");

CREATE INDEX "IX_StaffUsers_CrewId" ON "StaffUsers" ("CrewId");

CREATE UNIQUE INDEX "IX_StaffUsers_Username" ON "StaffUsers" ("Username");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261219002757_InitialCreate', '10.0.16');

COMMIT;

BEGIN TRANSACTION;
ALTER TABLE "ServiceRequests" ADD "MaintenanceScheduleId" INTEGER NULL;

ALTER TABLE "ServiceRequests" ADD "Source" TEXT NOT NULL DEFAULT 'Resident';

CREATE TABLE "MaintenanceSchedules" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_MaintenanceSchedules" PRIMARY KEY AUTOINCREMENT,
    "ParkId" INTEGER NOT NULL,
    "Category" TEXT NOT NULL,
    "Title" TEXT NOT NULL,
    "Instructions" TEXT NOT NULL,
    "IntervalDays" INTEGER NOT NULL,
    "NextDueUtc" TEXT NOT NULL,
    "LeadDays" INTEGER NOT NULL,
    "Latitude" REAL NULL,
    "Longitude" REAL NULL,
    "Active" INTEGER NOT NULL,
    "LastRequestId" TEXT NULL,
    "LastGeneratedAtUtc" TEXT NULL,
    "SkippedCount" INTEGER NOT NULL,
    CONSTRAINT "FK_MaintenanceSchedules_Parks_ParkId" FOREIGN KEY ("ParkId") REFERENCES "Parks" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_ServiceRequests_MaintenanceScheduleId" ON "ServiceRequests" ("MaintenanceScheduleId");

CREATE INDEX "IX_MaintenanceSchedules_Active_NextDueUtc" ON "MaintenanceSchedules" ("Active", "NextDueUtc");

CREATE INDEX "IX_MaintenanceSchedules_ParkId" ON "MaintenanceSchedules" ("ParkId");

CREATE TABLE "ef_temp_ServiceRequests" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ServiceRequests" PRIMARY KEY,
    "AssignedCrewId" INTEGER NULL,
    "Category" TEXT NOT NULL,
    "ConcurrencyStamp" TEXT NOT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "DuplicateOfId" TEXT NULL,
    "IsSafetyHazard" INTEGER NOT NULL,
    "Latitude" REAL NOT NULL,
    "Longitude" REAL NOT NULL,
    "MaintenanceScheduleId" INTEGER NULL,
    "ParkId" INTEGER NULL,
    "PriorityScore" INTEGER NOT NULL,
    "ReportCount" INTEGER NOT NULL,
    "ReporterContact" TEXT NULL,
    "ResolutionNotes" TEXT NULL,
    "ResolvedAtUtc" TEXT NULL,
    "SlaBreached" INTEGER NOT NULL,
    "SlaDueAtUtc" TEXT NOT NULL,
    "Source" TEXT NOT NULL DEFAULT 'Resident',
    "Status" TEXT NOT NULL,
    "TrackingCode" TEXT NOT NULL,
    "UpdatedAtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_ServiceRequests_Crews_AssignedCrewId" FOREIGN KEY ("AssignedCrewId") REFERENCES "Crews" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_MaintenanceSchedules_MaintenanceScheduleId" FOREIGN KEY ("MaintenanceScheduleId") REFERENCES "MaintenanceSchedules" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_Parks_ParkId" FOREIGN KEY ("ParkId") REFERENCES "Parks" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_ServiceRequests_DuplicateOfId" FOREIGN KEY ("DuplicateOfId") REFERENCES "ServiceRequests" ("Id") ON DELETE RESTRICT
);

INSERT INTO "ef_temp_ServiceRequests" ("Id", "AssignedCrewId", "Category", "ConcurrencyStamp", "CreatedAtUtc", "Description", "DuplicateOfId", "IsSafetyHazard", "Latitude", "Longitude", "MaintenanceScheduleId", "ParkId", "PriorityScore", "ReportCount", "ReporterContact", "ResolutionNotes", "ResolvedAtUtc", "SlaBreached", "SlaDueAtUtc", "Source", "Status", "TrackingCode", "UpdatedAtUtc")
SELECT "Id", "AssignedCrewId", "Category", "ConcurrencyStamp", "CreatedAtUtc", "Description", "DuplicateOfId", "IsSafetyHazard", "Latitude", "Longitude", "MaintenanceScheduleId", "ParkId", "PriorityScore", "ReportCount", "ReporterContact", "ResolutionNotes", "ResolvedAtUtc", "SlaBreached", "SlaDueAtUtc", "Source", "Status", "TrackingCode", "UpdatedAtUtc"
FROM "ServiceRequests";

COMMIT;

PRAGMA foreign_keys = 0;

BEGIN TRANSACTION;
DROP TABLE "ServiceRequests";

ALTER TABLE "ef_temp_ServiceRequests" RENAME TO "ServiceRequests";

COMMIT;

PRAGMA foreign_keys = 1;

BEGIN TRANSACTION;
CREATE INDEX "IX_ServiceRequests_AssignedCrewId" ON "ServiceRequests" ("AssignedCrewId");

CREATE INDEX "IX_ServiceRequests_Category_Status_Latitude_Longitude" ON "ServiceRequests" ("Category", "Status", "Latitude", "Longitude");

CREATE INDEX "IX_ServiceRequests_DuplicateOfId" ON "ServiceRequests" ("DuplicateOfId");

CREATE INDEX "IX_ServiceRequests_MaintenanceScheduleId" ON "ServiceRequests" ("MaintenanceScheduleId");

CREATE INDEX "IX_ServiceRequests_ParkId" ON "ServiceRequests" ("ParkId");

CREATE INDEX "IX_ServiceRequests_Status_PriorityScore" ON "ServiceRequests" ("Status", "PriorityScore");

CREATE INDEX "IX_ServiceRequests_Status_SlaDueAtUtc" ON "ServiceRequests" ("Status", "SlaDueAtUtc");

CREATE UNIQUE INDEX "IX_ServiceRequests_TrackingCode" ON "ServiceRequests" ("TrackingCode");

COMMIT;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261219003113_AddPreventiveMaintenance', '10.0.16');

BEGIN TRANSACTION;
CREATE TABLE "Notifications" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Notifications" PRIMARY KEY AUTOINCREMENT,
    "ServiceRequestId" TEXT NOT NULL,
    "Channel" TEXT NOT NULL,
    "Recipient" TEXT NOT NULL,
    "Template" TEXT NOT NULL,
    "PayloadJson" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "Attempts" INTEGER NOT NULL,
    "NextAttemptAtUtc" TEXT NOT NULL,
    "LeaseExpiresAtUtc" TEXT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "SentAtUtc" TEXT NULL,
    "ProviderMessageId" TEXT NULL,
    "LastError" TEXT NULL,
    CONSTRAINT "FK_Notifications_ServiceRequests_ServiceRequestId" FOREIGN KEY ("ServiceRequestId") REFERENCES "ServiceRequests" ("Id") ON DELETE CASCADE
);

CREATE TABLE "RequestSubscribers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_RequestSubscribers" PRIMARY KEY AUTOINCREMENT,
    "ServiceRequestId" TEXT NOT NULL,
    "Channel" TEXT NOT NULL,
    "Recipient" TEXT NOT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_RequestSubscribers_ServiceRequests_ServiceRequestId" FOREIGN KEY ("ServiceRequestId") REFERENCES "ServiceRequests" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_Notifications_ServiceRequestId" ON "Notifications" ("ServiceRequestId");

CREATE INDEX "IX_Notifications_Status_NextAttemptAtUtc" ON "Notifications" ("Status", "NextAttemptAtUtc");

CREATE UNIQUE INDEX "IX_RequestSubscribers_ServiceRequestId_Recipient" ON "RequestSubscribers" ("ServiceRequestId", "Recipient");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261219004126_AddNotificationOutbox', '10.0.16');

COMMIT;

BEGIN TRANSACTION;
ALTER TABLE "ServiceRequests" ADD "AssetId" INTEGER NULL;

CREATE TABLE "Assets" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Assets" PRIMARY KEY AUTOINCREMENT,
    "ParkId" INTEGER NOT NULL,
    "Kind" TEXT NOT NULL,
    "Tag" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Latitude" REAL NOT NULL,
    "Longitude" REAL NOT NULL,
    "InstalledOn" TEXT NULL,
    "Active" INTEGER NOT NULL,
    "RetiredAtUtc" TEXT NULL,
    "Notes" TEXT NULL,
    CONSTRAINT "FK_Assets_Parks_ParkId" FOREIGN KEY ("ParkId") REFERENCES "Parks" ("Id") ON DELETE RESTRICT
);

CREATE INDEX "IX_ServiceRequests_AssetId_CreatedAtUtc" ON "ServiceRequests" ("AssetId", "CreatedAtUtc");

CREATE INDEX "IX_Assets_Active_Kind_Latitude" ON "Assets" ("Active", "Kind", "Latitude");

CREATE INDEX "IX_Assets_ParkId" ON "Assets" ("ParkId");

CREATE UNIQUE INDEX "IX_Assets_Tag" ON "Assets" ("Tag");

CREATE TABLE "ef_temp_ServiceRequests" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ServiceRequests" PRIMARY KEY,
    "AssetId" INTEGER NULL,
    "AssignedCrewId" INTEGER NULL,
    "Category" TEXT NOT NULL,
    "ConcurrencyStamp" TEXT NOT NULL,
    "CreatedAtUtc" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "DuplicateOfId" TEXT NULL,
    "IsSafetyHazard" INTEGER NOT NULL,
    "Latitude" REAL NOT NULL,
    "Longitude" REAL NOT NULL,
    "MaintenanceScheduleId" INTEGER NULL,
    "ParkId" INTEGER NULL,
    "PriorityScore" INTEGER NOT NULL,
    "ReportCount" INTEGER NOT NULL,
    "ReporterContact" TEXT NULL,
    "ResolutionNotes" TEXT NULL,
    "ResolvedAtUtc" TEXT NULL,
    "SlaBreached" INTEGER NOT NULL,
    "SlaDueAtUtc" TEXT NOT NULL,
    "Source" TEXT NOT NULL DEFAULT 'Resident',
    "Status" TEXT NOT NULL,
    "TrackingCode" TEXT NOT NULL,
    "UpdatedAtUtc" TEXT NOT NULL,
    CONSTRAINT "FK_ServiceRequests_Assets_AssetId" FOREIGN KEY ("AssetId") REFERENCES "Assets" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_Crews_AssignedCrewId" FOREIGN KEY ("AssignedCrewId") REFERENCES "Crews" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_MaintenanceSchedules_MaintenanceScheduleId" FOREIGN KEY ("MaintenanceScheduleId") REFERENCES "MaintenanceSchedules" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_Parks_ParkId" FOREIGN KEY ("ParkId") REFERENCES "Parks" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_ServiceRequests_ServiceRequests_DuplicateOfId" FOREIGN KEY ("DuplicateOfId") REFERENCES "ServiceRequests" ("Id") ON DELETE RESTRICT
);

INSERT INTO "ef_temp_ServiceRequests" ("Id", "AssetId", "AssignedCrewId", "Category", "ConcurrencyStamp", "CreatedAtUtc", "Description", "DuplicateOfId", "IsSafetyHazard", "Latitude", "Longitude", "MaintenanceScheduleId", "ParkId", "PriorityScore", "ReportCount", "ReporterContact", "ResolutionNotes", "ResolvedAtUtc", "SlaBreached", "SlaDueAtUtc", "Source", "Status", "TrackingCode", "UpdatedAtUtc")
SELECT "Id", "AssetId", "AssignedCrewId", "Category", "ConcurrencyStamp", "CreatedAtUtc", "Description", "DuplicateOfId", "IsSafetyHazard", "Latitude", "Longitude", "MaintenanceScheduleId", "ParkId", "PriorityScore", "ReportCount", "ReporterContact", "ResolutionNotes", "ResolvedAtUtc", "SlaBreached", "SlaDueAtUtc", "Source", "Status", "TrackingCode", "UpdatedAtUtc"
FROM "ServiceRequests";

COMMIT;

PRAGMA foreign_keys = 0;

BEGIN TRANSACTION;
DROP TABLE "ServiceRequests";

ALTER TABLE "ef_temp_ServiceRequests" RENAME TO "ServiceRequests";

COMMIT;

PRAGMA foreign_keys = 1;

BEGIN TRANSACTION;
CREATE INDEX "IX_ServiceRequests_AssetId_CreatedAtUtc" ON "ServiceRequests" ("AssetId", "CreatedAtUtc");

CREATE INDEX "IX_ServiceRequests_AssignedCrewId" ON "ServiceRequests" ("AssignedCrewId");

CREATE INDEX "IX_ServiceRequests_Category_Status_Latitude_Longitude" ON "ServiceRequests" ("Category", "Status", "Latitude", "Longitude");

CREATE INDEX "IX_ServiceRequests_DuplicateOfId" ON "ServiceRequests" ("DuplicateOfId");

CREATE INDEX "IX_ServiceRequests_MaintenanceScheduleId" ON "ServiceRequests" ("MaintenanceScheduleId");

CREATE INDEX "IX_ServiceRequests_ParkId" ON "ServiceRequests" ("ParkId");

CREATE INDEX "IX_ServiceRequests_Status_PriorityScore" ON "ServiceRequests" ("Status", "PriorityScore");

CREATE INDEX "IX_ServiceRequests_Status_SlaDueAtUtc" ON "ServiceRequests" ("Status", "SlaDueAtUtc");

CREATE UNIQUE INDEX "IX_ServiceRequests_TrackingCode" ON "ServiceRequests" ("TrackingCode");

COMMIT;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261219010940_AddAssetRegistry', '10.0.16');

