using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class PartitionBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE "BookingArchiveJobs" (
                    "Id" uuid NOT NULL,
                    "MonthStartUtc" timestamp with time zone NOT NULL,
                    "Status" text NOT NULL,
                    "TotalRows" bigint NOT NULL,
                    "MovedRows" bigint NOT NULL,
                    "RequestedAtUtc" timestamp with time zone NOT NULL,
                    "StartedAtUtc" timestamp with time zone NULL,
                    "CompletedAtUtc" timestamp with time zone NULL,
                    "Error" text NULL,
                    CONSTRAINT "PK_BookingArchiveJobs" PRIMARY KEY ("Id")
                );
                CREATE UNIQUE INDEX "UX_BookingArchiveJobs_MonthStartUtc"
                    ON "BookingArchiveJobs" ("MonthStartUtc");

                CREATE TABLE "BookingsArchive" (
                    "Id" uuid NOT NULL,
                    "SlotId" uuid NOT NULL,
                    "PatientId" uuid NOT NULL,
                    "CreatedAtUtc" timestamp with time zone NOT NULL,
                    "SlotStartsAtUtc" timestamp with time zone NOT NULL,
                    "Version" bigint NOT NULL,
                    "ArchivedAtUtc" timestamp with time zone NOT NULL,
                    CONSTRAINT "PK_BookingsArchive" PRIMARY KEY ("Id")
                );
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "Bookings" RENAME TO "Bookings_legacy";
                ALTER TABLE "Bookings_legacy" DROP CONSTRAINT "FK_Bookings_Patients_PatientId";
                ALTER TABLE "Bookings_legacy" DROP CONSTRAINT "FK_Bookings_Slots_SlotId";
                ALTER TABLE "Bookings_legacy" DROP CONSTRAINT "PK_Bookings";
                DROP INDEX "IX_Bookings_PatientId";
                DROP INDEX "IX_Bookings_SlotId";

                ALTER TABLE "Bookings_legacy" ADD COLUMN "SlotStartsAtUtc" timestamp with time zone NULL;
                UPDATE "Bookings_legacy" AS booking
                SET "SlotStartsAtUtc" = slot."StartsAtUtc"
                FROM "Slots" AS slot
                WHERE slot."Id" = booking."SlotId";
                ALTER TABLE "Bookings_legacy" ALTER COLUMN "SlotStartsAtUtc" SET NOT NULL;

                CREATE TABLE "Bookings" (
                    "Id" uuid NOT NULL,
                    "SlotId" uuid NOT NULL,
                    "PatientId" uuid NOT NULL,
                    "CreatedAtUtc" timestamp with time zone NOT NULL,
                    "SlotStartsAtUtc" timestamp with time zone NOT NULL,
                    "Version" bigint NOT NULL DEFAULT 1,
                    CONSTRAINT "PK_Bookings" PRIMARY KEY ("Id", "SlotStartsAtUtc"),
                    CONSTRAINT "FK_Bookings_Patients_PatientId"
                        FOREIGN KEY ("PatientId") REFERENCES "Patients" ("Id") ON DELETE CASCADE,
                    CONSTRAINT "FK_Bookings_Slots_SlotId"
                        FOREIGN KEY ("SlotId") REFERENCES "Slots" ("Id") ON DELETE RESTRICT
                ) PARTITION BY RANGE ("SlotStartsAtUtc");
                CREATE INDEX "IX_Bookings_PatientId" ON "Bookings" ("PatientId");
                CREATE UNIQUE INDEX "IX_Bookings_SlotId" ON "Bookings" ("SlotId", "SlotStartsAtUtc");

                DO $$
                DECLARE
                    month_start date;
                BEGIN
                    FOR month_start IN
                        SELECT DISTINCT
                            date_trunc('month', "SlotStartsAtUtc" AT TIME ZONE 'UTC')::date
                        FROM "Bookings_legacy"
                        UNION
                        SELECT (
                            date_trunc('month', now() AT TIME ZONE 'UTC')
                            + (offset_months || ' months')::interval
                        )::date
                        FROM generate_series(0, 12) AS offset_months
                    LOOP
                        EXECUTE format(
                            'CREATE TABLE %I PARTITION OF "Bookings" FOR VALUES FROM (%L) TO (%L)',
                            'Bookings_' || to_char(month_start, 'YYYY_MM'),
                            (month_start::timestamp AT TIME ZONE 'UTC'),
                            ((month_start + interval '1 month')::timestamp AT TIME ZONE 'UTC'));
                    END LOOP;
                END $$;

                INSERT INTO "Bookings"
                    ("Id", "SlotId", "PatientId", "CreatedAtUtc", "SlotStartsAtUtc", "Version")
                SELECT
                    "Id", "SlotId", "PatientId", "CreatedAtUtc", "SlotStartsAtUtc", "Version"
                FROM "Bookings_legacy";
                DROP TABLE "Bookings_legacy";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Bookings" RENAME TO "Bookings_partitioned";
                ALTER TABLE "Bookings_partitioned" DROP CONSTRAINT "FK_Bookings_Patients_PatientId";
                ALTER TABLE "Bookings_partitioned" DROP CONSTRAINT "FK_Bookings_Slots_SlotId";
                ALTER TABLE "Bookings_partitioned" DROP CONSTRAINT "PK_Bookings";
                DROP INDEX "IX_Bookings_PatientId";
                DROP INDEX "IX_Bookings_SlotId";

                CREATE TABLE "Bookings" (
                    "Id" uuid NOT NULL,
                    "SlotId" uuid NOT NULL,
                    "PatientId" uuid NOT NULL,
                    "CreatedAtUtc" timestamp with time zone NOT NULL,
                    "Version" bigint NOT NULL DEFAULT 1,
                    CONSTRAINT "PK_Bookings" PRIMARY KEY ("Id"),
                    CONSTRAINT "FK_Bookings_Patients_PatientId"
                        FOREIGN KEY ("PatientId") REFERENCES "Patients" ("Id") ON DELETE CASCADE,
                    CONSTRAINT "FK_Bookings_Slots_SlotId"
                        FOREIGN KEY ("SlotId") REFERENCES "Slots" ("Id") ON DELETE RESTRICT
                );
                CREATE INDEX "IX_Bookings_PatientId" ON "Bookings" ("PatientId");
                CREATE UNIQUE INDEX "IX_Bookings_SlotId" ON "Bookings" ("SlotId");

                INSERT INTO "Bookings" ("Id", "SlotId", "PatientId", "CreatedAtUtc", "Version")
                SELECT "Id", "SlotId", "PatientId", "CreatedAtUtc", "Version"
                FROM "Bookings_partitioned";
                DROP TABLE "Bookings_partitioned" CASCADE;

                DROP TABLE "BookingsArchive";
                DROP TABLE "BookingArchiveJobs";
                """);
        }
    }
}
