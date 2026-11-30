\set ON_ERROR_STOP on

BEGIN;

DO $$
BEGIN
    IF current_database() <> 'pulseboard_public' OR current_user <> 'pulseboard_public' THEN
        RAISE EXCEPTION 'The public check requires the pulseboard_public database and role.';
    END IF;
END
$$;

INSERT INTO monitoring."Checks"
    ("Id", "Name", "Url", "Interval", "FailureThreshold", "Status",
     "ConsecutiveFailures", "CreatedAt", "LastCheckedAt", "NextCheckAt")
VALUES
    ('e6b9a723-86cd-4a83-8874-c1c04d644c1c', 'MoodFlicks',
     'https://mood-flicks.vishnurana.online/', interval '60 seconds', 3, 'Pending',
     0, now(), NULL, now())
ON CONFLICT ("Id") DO NOTHING;

COMMIT;
