ALTER TABLE billing ADD COLUMN cancelled INTEGER NOT NULL DEFAULT 0 CHECK(cancelled IN (0,1));
CREATE VIEW invoice_balances AS
  SELECT bill_id,invoice_number,patient_id,appointment_id,admission_id,service_description,
         CASE WHEN cancelled THEN 0 ELSE service_charges END AS service_charges,
         amount_paid,payment_date,payment_method,CASE WHEN cancelled THEN 'Cancelled' ELSE status END AS status,
         notes,created_at FROM billing;
CREATE VIEW payment_ledger AS
  SELECT * FROM payment_transactions
  UNION ALL
  SELECT -o.id,o.bill,-CAST(json_extract(o.fields,'$.Amount') AS REAL),date(o.created,'localtime'),
         json_extract(o.fields,'$.Method'),'Refund · '||json_extract(o.fields,'$.Reason'),u.username,o.created
    FROM operations o JOIN users u ON o.owner=u.user_id WHERE o.kind='adjustments' AND o.status='Refunded';
CREATE TRIGGER cancelled_invoice BEFORE UPDATE ON billing WHEN OLD.cancelled=1
BEGIN SELECT RAISE(ABORT,'Linked cancellation'); END;
CREATE TRIGGER prevent_duplicate_stay BEFORE INSERT ON admissions
WHEN NEW.status='Admitted' AND EXISTS(SELECT 1 FROM admissions WHERE patient_id=NEW.patient_id AND status='Admitted')
BEGIN SELECT RAISE(ABORT,'Linked admission'); END;
