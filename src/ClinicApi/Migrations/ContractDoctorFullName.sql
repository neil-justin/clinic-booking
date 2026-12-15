-- Run only after every app instance still using "Name" is gone.
BEGIN;

DROP TRIGGER IF EXISTS doctor_name_sync ON "Doctors";
DROP FUNCTION IF EXISTS sync_doctor_name();
ALTER TABLE "Doctors" ALTER COLUMN "FullName" SET NOT NULL;
ALTER TABLE "Doctors" DROP COLUMN "Name";

COMMIT;
