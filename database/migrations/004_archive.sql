CREATE UNIQUE INDEX archived_patient ON operations(patient) WHERE kind='archive' AND status='Archived';
CREATE VIEW active_patients AS SELECT * FROM patients p WHERE NOT EXISTS (
 SELECT 1 FROM operations WHERE patient=p.patient_id AND kind='archive' AND status='Archived'
);
CREATE TRIGGER require_active_booking BEFORE INSERT ON appointments
WHEN NOT EXISTS(SELECT 1 FROM active_patients WHERE patient_id=NEW.patient_id)
BEGIN SELECT RAISE(ABORT,'Linked archive'); END;
CREATE TRIGGER require_active_stay BEFORE INSERT ON admissions
WHEN NOT EXISTS(SELECT 1 FROM active_patients WHERE patient_id=NEW.patient_id)
BEGIN SELECT RAISE(ABORT,'Linked archive'); END;
CREATE TRIGGER protect_released_stay BEFORE UPDATE ON admissions
WHEN EXISTS(SELECT 1 FROM operations WHERE admission=OLD.admission_id AND status='Discharged')
AND OLD.status='Discharged'
BEGIN SELECT RAISE(ABORT,'Linked admission'); END;
