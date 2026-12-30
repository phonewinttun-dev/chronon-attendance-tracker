CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

CREATE TABLE IF NOT EXISTS public."TblRole" (
  "RoleId" integer GENERATED ALWAYS AS IDENTITY NOT NULL,
  "RoleName" text,
  "DeleteFlag" boolean DEFAULT false,
  CONSTRAINT tblrole_pkey PRIMARY KEY ("RoleId")
);

CREATE TABLE IF NOT EXISTS public."TblPermission" (
  "PermissionId" integer GENERATED ALWAYS AS IDENTITY NOT NULL,
  "PermissionName" text,
  "DeleteFlag" boolean DEFAULT false,
  CONSTRAINT tblpermission_pkey PRIMARY KEY ("PermissionId")
);

CREATE TABLE IF NOT EXISTS public."TblRolePermission" (
  "RolePermissionId" integer GENERATED ALWAYS AS IDENTITY NOT NULL,
  "RoleId" integer,
  "PermissionId" integer,
  "DeleteFlag" boolean DEFAULT false,
  CONSTRAINT tblrolepermission_pkey PRIMARY KEY ("RolePermissionId"),
  CONSTRAINT tblrolepermission_role_id_fkey FOREIGN KEY ("RoleId") REFERENCES public."TblRole"("RoleId"),
  CONSTRAINT tblrolepermission_permission_id_fkey FOREIGN KEY ("PermissionId") REFERENCES public."TblPermission"("PermissionId")
);

CREATE TABLE IF NOT EXISTS public."TblUser" (
  "UserId" integer GENERATED ALWAYS AS IDENTITY NOT NULL,
  "RoleId" integer,
  "FullName" text,
  "Email" text,
  "MobileNum" text,
  "PasswordHash" text,
  "CreatedAt" timestamp with time zone DEFAULT now(),
  "UpdatedAt" timestamp with time zone DEFAULT now(),
  "DeleteFlag" boolean DEFAULT false,
  CONSTRAINT tbluser_pkey PRIMARY KEY ("UserId"),
  CONSTRAINT tbluser_role_id_fkey FOREIGN KEY ("RoleId") REFERENCES public."TblRole"("RoleId")
);

CREATE TABLE IF NOT EXISTS public."TblUserToken" (
  "UserTokenId" integer GENERATED ALWAYS AS IDENTITY NOT NULL,
  "UserId" integer,
  "RefreshToken" text NOT NULL,
  "IsRevoked" boolean DEFAULT false,
  "ExpiresAt" timestamp with time zone,
  "CreatedAt" timestamp with time zone DEFAULT now(),
  "UpdatedAt" timestamp with time zone DEFAULT now(),
  "DeleteFlag" boolean DEFAULT false,
  CONSTRAINT tblusertoken_pkey PRIMARY KEY ("UserTokenId"),
  CONSTRAINT tblusertoken_user_id_fkey FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId")
);

CREATE TABLE IF NOT EXISTS public."TblSemester" (
  "Id" bigint GENERATED ALWAYS AS IDENTITY NOT NULL,
  "Name" text NOT NULL,
  "StartDate" date NOT NULL,
  "EndDate" date NOT NULL,
  "LectureEndDate" date,
  "IsDeleted" boolean NOT NULL DEFAULT false,
  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UserId" integer,
  CONSTRAINT tblsemester_pkey PRIMARY KEY ("Id"),
  CONSTRAINT "FK_TblSemester_User" FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public."TblModule" (
  "Id" bigint GENERATED ALWAYS AS IDENTITY NOT NULL,
  "Name" text NOT NULL,
  "ModuleCode" text NOT NULL,
  "TeacherName" text,
  "IsDeleted" boolean NOT NULL DEFAULT false,
  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "SemesterId" bigint,
  "UserId" integer,
  CONSTRAINT tblmodule_pkey PRIMARY KEY ("Id"),
  CONSTRAINT tblmodule_semester_id_fkey FOREIGN KEY ("SemesterId") REFERENCES public."TblSemester"("Id"),
  CONSTRAINT "FK_TblModule_User" FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public."TblRecurringSchedule" (
  "Id" bigint GENERATED ALWAYS AS IDENTITY NOT NULL,
  "ModuleId" bigint NOT NULL,
  "SemesterId" bigint NOT NULL,
  "DayOfWeek" smallint NOT NULL CHECK ("DayOfWeek" >= 0 AND "DayOfWeek" <= 6),
  "StartTime" time without time zone NOT NULL,
  "EndTime" time without time zone NOT NULL,
  "EffectiveStartDate" date,
  "EffectiveEndDate" date,
  "IsActive" boolean NOT NULL DEFAULT true,
  "IsDeleted" boolean NOT NULL DEFAULT false,
  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UserId" integer,
  CONSTRAINT tblrecurringschedule_pkey PRIMARY KEY ("Id"),
  CONSTRAINT recurring_schedules_module_id_fkey FOREIGN KEY ("ModuleId") REFERENCES public."TblModule"("Id"),
  CONSTRAINT recurring_schedules_semester_id_fkey FOREIGN KEY ("SemesterId") REFERENCES public."TblSemester"("Id"),
  CONSTRAINT "FK_TblRecurringSchedule_User" FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public."TblSession" (
  "Id" bigint GENERATED ALWAYS AS IDENTITY NOT NULL,
  "RecurringScheduleId" bigint NOT NULL,
  "ModuleId" bigint NOT NULL,
  "SemesterId" bigint NOT NULL,
  "SessionDate" date NOT NULL,
  "StartDatetime" timestamp with time zone NOT NULL,
  "EndDatetime" timestamp with time zone NOT NULL,
  "Status" text NOT NULL DEFAULT 'Not Marked'::text CHECK ("Status" = ANY (ARRAY['Not Marked'::text, 'Present'::text, 'Absent'::text, 'Cancelled'::text, 'Holiday'::text])),
  "MagicLinkToken" uuid NOT NULL DEFAULT uuid_generate_v4(),
  "GoogleEventId" text,
  "IsDeleted" boolean NOT NULL DEFAULT false,
  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  "UserId" integer,
  CONSTRAINT tblsession_pkey PRIMARY KEY ("Id"),
  CONSTRAINT "TblSession_MagicLinkToken_key" UNIQUE ("MagicLinkToken"),
  CONSTRAINT class_sessions_recurring_schedule_id_fkey FOREIGN KEY ("RecurringScheduleId") REFERENCES public."TblRecurringSchedule"("Id"),
  CONSTRAINT class_sessions_module_id_fkey FOREIGN KEY ("ModuleId") REFERENCES public."TblModule"("Id"),
  CONSTRAINT class_sessions_semester_id_fkey FOREIGN KEY ("SemesterId") REFERENCES public."TblSemester"("Id"),
  CONSTRAINT "FK_TblSession_User" FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId") ON DELETE CASCADE
);

-- Migration for existing databases: Time-bound Recurring Schedules
ALTER TABLE public."TblRecurringSchedule"
ADD COLUMN IF NOT EXISTS "EffectiveStartDate" date,
ADD COLUMN IF NOT EXISTS "EffectiveEndDate" date;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'check_recurring_schedule_dates'
    ) THEN
        ALTER TABLE public."TblRecurringSchedule"
        ADD CONSTRAINT check_recurring_schedule_dates 
        CHECK ("EffectiveStartDate" IS NULL OR "EffectiveEndDate" IS NULL OR "EffectiveStartDate" <= "EffectiveEndDate");
    END IF;
END $$;

-- Migration for Email OTP Registration & Forgot Password
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                 WHERE table_schema = 'public' AND table_name = 'TblUser' AND column_name = 'IsEmailVerified') THEN
    ALTER TABLE public."TblUser" ADD COLUMN "IsEmailVerified" boolean NOT NULL DEFAULT false;
    UPDATE public."TblUser" SET "IsEmailVerified" = true; -- only on first add (FR-016)
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS public."TblOtpCode" (
  "OtpCodeId" integer GENERATED ALWAYS AS IDENTITY NOT NULL,
  "UserId" integer NOT NULL,
  "Purpose" text NOT NULL,
  "CodeHash" text NOT NULL,
  "ExpiresAt" timestamp with time zone NOT NULL,
  "FailedAttempts" integer NOT NULL DEFAULT 0,
  "ConsumedAt" timestamp with time zone,
  "CreatedAt" timestamp with time zone DEFAULT now(),
  "UpdatedAt" timestamp with time zone DEFAULT now(),
  "DeleteFlag" boolean DEFAULT false,
  CONSTRAINT tblotpcode_pkey PRIMARY KEY ("OtpCodeId"),
  CONSTRAINT tblotpcode_user_id_fkey FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId"),
  CONSTRAINT tblotpcode_purpose_check CHECK ("Purpose" IN ('VerifyEmail','ResetPassword'))
);

CREATE INDEX IF NOT EXISTS ix_tblotpcode_user_purpose_created
  ON public."TblOtpCode" ("UserId", "Purpose", "CreatedAt" DESC);

-- Performance Indexes (005-fix-performance-bottlenecks)
CREATE INDEX IF NOT EXISTS ix_tbluser_email
  ON public."TblUser" ("Email");

CREATE INDEX IF NOT EXISTS ix_tblusertoken_refreshtoken
  ON public."TblUserToken" ("RefreshToken");

CREATE INDEX IF NOT EXISTS ix_tblsession_semester_deleted_date
  ON public."TblSession" ("SemesterId", "IsDeleted", "SessionDate");

-- Registration needs the User role, and role management needs the Admin role
INSERT INTO public."TblRole" ("RoleName")
SELECT name FROM (VALUES ('Admin'), ('User')) AS required(name)
WHERE NOT EXISTS (SELECT 1 FROM public."TblRole" r WHERE r."RoleName" = name AND r."DeleteFlag" IS NOT TRUE);

-- Migration: one active session per schedule slot
-- ScheduledDate is the date the schedule created the session for. It stays the same when the user moves the session.
ALTER TABLE public."TblSession"
  ADD COLUMN IF NOT EXISTS "ScheduledDate" date,
  ADD COLUMN IF NOT EXISTS "DeletedByUser" boolean NOT NULL DEFAULT false;
UPDATE public."TblSession" SET "ScheduledDate" = "SessionDate" WHERE "ScheduledDate" IS NULL;
ALTER TABLE public."TblSession" ALTER COLUMN "ScheduledDate" SET NOT NULL;

-- Keep the marked copy, then the oldest. Hide the other copies.
UPDATE public."TblSession" s SET "IsDeleted" = true
FROM (
  SELECT "Id", row_number() OVER (
    PARTITION BY "RecurringScheduleId", "ScheduledDate"
    ORDER BY ("Status" IN ('Present', 'Absent')) DESC, ("Status" = 'Cancelled') DESC, "Id") AS copy_number
  FROM public."TblSession" WHERE NOT "IsDeleted"
) ranked
WHERE s."Id" = ranked."Id" AND ranked.copy_number > 1;

CREATE UNIQUE INDEX IF NOT EXISTS ux_tblsession_schedule_slot_active
  ON public."TblSession" ("RecurringScheduleId", "ScheduledDate") WHERE NOT "IsDeleted";

-- Migration: Account lockout after 5 failed auth/OTP attempts (15 minutes)
ALTER TABLE public."TblUser"
  ADD COLUMN IF NOT EXISTS "FailedAuthAttempts" integer NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS "LockoutEnd" timestamp with time zone;

-- Seed RBAC permissions and default User role permissions idempotently
INSERT INTO public."TblPermission" ("PermissionName")
SELECT permission_name FROM (VALUES
  ('Permissions.Roles.View'),
  ('Permissions.Roles.Manage'),
  ('Permissions.Modules.View'),
  ('Permissions.Modules.Create'),
  ('Permissions.Modules.Update'),
  ('Permissions.Modules.Delete'),
  ('Permissions.Semesters.View'),
  ('Permissions.Semesters.Create'),
  ('Permissions.Semesters.Update'),
  ('Permissions.Semesters.Delete'),
  ('Permissions.ClassSessions.View'),
  ('Permissions.ClassSessions.Manage'),
  ('Permissions.ClassSessions.Delete'),
  ('Permissions.Analytics.View'),
  ('Permissions.RecurringSchedules.View'),
  ('Permissions.RecurringSchedules.Manage'),
  ('Permissions.GoogleCalendar.Manage'),
  ('Permissions.Search.View')
) AS required_permissions(permission_name)
WHERE NOT EXISTS (
  SELECT 1 FROM public."TblPermission" existing_perm
  WHERE existing_perm."PermissionName" = required_permissions.permission_name
    AND existing_perm."DeleteFlag" IS NOT TRUE
);

INSERT INTO public."TblRolePermission" ("RoleId", "PermissionId")
SELECT role_row."RoleId", perm_row."PermissionId"
FROM public."TblRole" role_row
JOIN public."TblPermission" perm_row
  ON perm_row."PermissionName" NOT IN ('Permissions.Roles.View', 'Permissions.Roles.Manage')
WHERE role_row."RoleName" = 'User'
  AND role_row."DeleteFlag" IS NOT TRUE
  AND perm_row."DeleteFlag" IS NOT TRUE
  AND NOT EXISTS (
    SELECT 1 FROM public."TblRolePermission" existing_rp
    WHERE existing_rp."RoleId" = role_row."RoleId"
      AND existing_rp."PermissionId" = perm_row."PermissionId"
      AND existing_rp."DeleteFlag" IS NOT TRUE
  );

-- Migration: Remove deprecated TblHoliday table and Permissions.Holidays.* entries (replaced by ACST.Shared MyanmarCalendar)
DELETE FROM public."TblRolePermission"
WHERE "PermissionId" IN (
  SELECT "PermissionId" FROM public."TblPermission"
  WHERE "PermissionName" IN ('Permissions.Holidays.View', 'Permissions.Holidays.Manage')
);
DELETE FROM public."TblPermission"
WHERE "PermissionName" IN ('Permissions.Holidays.View', 'Permissions.Holidays.Manage');
DROP TABLE IF EXISTS public."TblHoliday";

-- Migration: External sign-in identities (006-google-sign-in)
-- No list of providers here, so a new provider needs no schema change.
CREATE TABLE IF NOT EXISTS public."TblUserExternalLogin" (
  "Provider" text NOT NULL,
  "SubjectId" text NOT NULL,
  "UserId" integer NOT NULL,
  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
  CONSTRAINT tbluserexternallogin_pkey PRIMARY KEY ("Provider", "SubjectId"),
  CONSTRAINT tbluserexternallogin_user_id_fkey FOREIGN KEY ("UserId") REFERENCES public."TblUser"("UserId") ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_tbluserexternallogin_user_provider
  ON public."TblUserExternalLogin" ("UserId", "Provider");

-- No policies: Supabase's public API roles must never read or add sign-in links.
ALTER TABLE public."TblUserExternalLogin" ENABLE ROW LEVEL SECURITY;

-- Migration: One active account per email, ignoring letter case and surrounding spaces
-- One block, so a conflict leaves every account unchanged.
DO $$
DECLARE
  conflicting_user_ids text;
BEGIN
  SELECT string_agg(user_ids, '; ') INTO conflicting_user_ids
  FROM (
    SELECT string_agg("UserId"::text, ', ' ORDER BY "UserId") AS user_ids
    FROM public."TblUser"
    WHERE "Email" IS NOT NULL AND "DeleteFlag" IS NOT TRUE
    GROUP BY lower(btrim("Email"))
    HAVING count(*) > 1
  ) duplicates;

  IF conflicting_user_ids IS NOT NULL THEN
    RAISE EXCEPTION 'Active accounts share an email. Resolve these UserId groups first: %', conflicting_user_ids;
  END IF;

  UPDATE public."TblUser" SET "Email" = lower(btrim("Email"))
  WHERE "DeleteFlag" IS NOT TRUE AND "Email" <> lower(btrim("Email"));

  CREATE UNIQUE INDEX IF NOT EXISTS ux_tbluser_email_active
    ON public."TblUser" (lower(btrim("Email"))) WHERE "Email" IS NOT NULL AND "DeleteFlag" IS NOT TRUE;
END $$;
