-- Seed one doctor and a full day of slots seven days from the database date.
INSERT INTO "Doctors" ("Id", "FullName")
VALUES ('11111111-1111-1111-1111-111111111111', 'Dr Load')
ON CONFLICT ("Id") DO NOTHING;

INSERT INTO "Slots" ("Id", "DoctorId", "StartsAtUtc", "IsBooked")
SELECT gen_random_uuid(), '11111111-1111-1111-1111-111111111111', slot_time, false
FROM (
  SELECT ((CURRENT_DATE + 7) + time '08:00') AT TIME ZONE 'UTC'
         + (n * interval '1 minute') AS slot_time
  FROM generate_series(0, 1020, 30) AS n
) AS candidate
WHERE NOT EXISTS (
  SELECT 1
  FROM "Slots" existing
  WHERE existing."DoctorId" = '11111111-1111-1111-1111-111111111111'
    AND existing."StartsAtUtc" = candidate.slot_time
);
