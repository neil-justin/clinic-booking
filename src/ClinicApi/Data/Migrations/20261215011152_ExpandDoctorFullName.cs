using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExpandDoctorFullName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FullName",
                table: "Doctors",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("""UPDATE "Doctors" SET "FullName" = "Name" WHERE "FullName" IS NULL;""");

            migrationBuilder.Sql("""ALTER TABLE "Doctors" ALTER COLUMN "Name" DROP NOT NULL;""");

            // keep both columns in step while old and new app versions overlap
            migrationBuilder.Sql("""
                CREATE FUNCTION sync_doctor_name() RETURNS trigger AS $$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW."FullName" IS NULL THEN NEW."FullName" := NEW."Name"; END IF;
                        IF NEW."Name" IS NULL THEN NEW."Name" := NEW."FullName"; END IF;
                    ELSIF NEW."Name" IS DISTINCT FROM OLD."Name" THEN
                        NEW."FullName" := NEW."Name";
                    ELSE
                        NEW."Name" := NEW."FullName";
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER doctor_name_sync
                BEFORE INSERT OR UPDATE ON "Doctors"
                FOR EACH ROW EXECUTE FUNCTION sync_doctor_name();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS doctor_name_sync ON "Doctors";
                DROP FUNCTION IF EXISTS sync_doctor_name();
                UPDATE "Doctors" SET "Name" = "FullName" WHERE "Name" IS NULL;
                ALTER TABLE "Doctors" ALTER COLUMN "Name" SET NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "FullName",
                table: "Doctors");
        }
    }
}
