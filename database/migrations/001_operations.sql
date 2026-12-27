ALTER TABLE users ADD COLUMN access_role TEXT;
ALTER TABLE users ADD COLUMN department_id INTEGER REFERENCES departments;
ALTER TABLE users ADD COLUMN doctor_id INTEGER REFERENCES doctors;
ALTER TABLE users ADD COLUMN patient_id INTEGER REFERENCES patients;
ALTER TABLE users ADD COLUMN email TEXT NOT NULL DEFAULT '';
ALTER TABLE users ADD COLUMN phone TEXT NOT NULL DEFAULT '';
ALTER TABLE users ADD COLUMN employee_number TEXT;
ALTER TABLE users ADD COLUMN approval TEXT DEFAULT 'Active';
ALTER TABLE users ADD COLUMN revision INTEGER NOT NULL DEFAULT 1;
CREATE UNIQUE INDEX employee_identity ON users(employee_number COLLATE NOCASE);
ALTER TABLE patients ADD COLUMN membership TEXT DEFAULT '';
ALTER TABLE patients ADD COLUMN allergies TEXT DEFAULT '';
ALTER TABLE patients ADD COLUMN national_id TEXT DEFAULT '';
ALTER TABLE patients ADD COLUMN insurance TEXT DEFAULT '';
CREATE UNIQUE INDEX patient_identity ON patients(national_id COLLATE NOCASE) WHERE national_id <> '';
ALTER TABLE appointments ADD COLUMN confirmation TEXT DEFAULT '';
CREATE UNIQUE INDEX booked_slot ON appointments(doctor_id,appointment_date,appointment_time) WHERE status='Scheduled';

CREATE TABLE branches(
 id INTEGER PRIMARY KEY, name TEXT UNIQUE NOT NULL COLLATE NOCASE, email TEXT, phone TEXT, address TEXT,
 active INTEGER NOT NULL DEFAULT 1, file_key TEXT UNIQUE NOT NULL
);
CREATE TABLE operations(
 id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, status TEXT NOT NULL,
 patient INTEGER REFERENCES patients, visit INTEGER REFERENCES operations,
 bill INTEGER REFERENCES billing, admission INTEGER REFERENCES admissions,
 owner INTEGER NOT NULL REFERENCES users, fields TEXT NOT NULL CHECK(json_valid(fields)),
 created TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, version INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX queue ON operations(kind,status,id);
CREATE INDEX clinical_history ON operations(patient,visit);
CREATE INDEX visit_records ON operations(visit,kind);
CREATE INDEX issued_bill ON operations(bill);
CREATE TABLE activity(
 id INTEGER PRIMARY KEY, actor TEXT NOT NULL, event TEXT NOT NULL, subject TEXT NOT NULL,
 snapshot TEXT, created TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE TRIGGER protect_activity BEFORE UPDATE ON activity BEGIN SELECT RAISE(ABORT,'Append only'); END;
CREATE TRIGGER retain_activity BEFORE DELETE ON activity BEGIN SELECT RAISE(ABORT,'Append only'); END;
CREATE TRIGGER protect_billed_services BEFORE UPDATE OF service_charges,patient_id,service_description ON billing
 WHEN EXISTS(SELECT 1 FROM operations WHERE bill=OLD.bill_id)
 BEGIN SELECT RAISE(ABORT,'Linked charge'); END;
CREATE TRIGGER protect_admissions BEFORE UPDATE ON admissions
 WHEN EXISTS(SELECT 1 FROM operations WHERE admission=OLD.admission_id AND status<>'Discharged')
 BEGIN SELECT RAISE(ABORT,'Linked admission'); END;
