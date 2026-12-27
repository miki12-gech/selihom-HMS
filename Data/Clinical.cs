using System.Text.Json;
using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    private static bool Pending(SqliteConnection c, int id, string kind) => c.ExecuteScalar<int>(
        "SELECT count(*) FROM operations WHERE visit=? AND kind=? AND status NOT IN ('Reviewed','Cancelled','External','Dispensed','Discharged','Rejected','Completed','Transfused','Discarded')", id, kind) > 0;

    private static void RefreshVisit(SqliteConnection c, Entry v, string kind, string action)
    {
        if (!Open(v.Status)) return;
        if (kind == "triage") { v.Status = "WAITING_CONSULTATION"; return; }
        if (kind == "stays" && action == "Release") { v.Status = "DISCHARGED"; return; }
        if (Pending(c, v.Id, "stays"))
        {
            v.Status = c.ExecuteScalar<string>("SELECT status FROM operations WHERE kind='stays' AND visit=? ORDER BY id DESC LIMIT 1", v.Id) switch
            {
                "Requested" => "ADMISSION_REQUESTED",
                "Admitted" => "ADMITTED",
                _ => "DISCHARGE_PENDING"
            };
            return;
        }
        bool waiting(string k) => c.ExecuteScalar<int>("SELECT count(*) FROM operations WHERE visit=? AND kind=? AND status NOT IN ('Verified','Reviewed')", v.Id, k) > 0;
        v.Status = waiting("lab") ? "PENDING_LAB" : waiting("imaging") ? "PENDING_IMAGING" :
            Pending(c, v.Id, "lab") ? "LAB_COMPLETED" : Pending(c, v.Id, "imaging") ? "IMAGING_COMPLETED" :
            Pending(c, v.Id, "prescriptions") ? "PENDING_PHARMACY" : "IN_CONSULTATION";
    }

    private static void CheckComplete(SqliteConnection c, int id, bool inpatient = false)
    {
        foreach (string kind in new[] { "lab", "imaging", "prescriptions", "surgery", "blood", "stays" })
            if (!(inpatient && kind == "stays")) Require(!Pending(c, id, kind), "Resolve outstanding " + kind + " first.");
    }

    private static void Apply(SqliteConnection c, Entry e, string action, UserSessionInfo u, Entry? v)
    {
        void unique(string key)
        {
            Require(c.ExecuteScalar<int>("SELECT count(*) FROM operations WHERE kind=? AND id<>? AND json_extract(fields,?)=? COLLATE NOCASE AND status<>'Archived'", e.Kind, e.Id, "$." + key, e.Get(key)) == 0, "Duplicate " + key);
        }
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        switch (e.Kind)
        {
            case "archive":
                if (action == "Create")
                {
                    Require(c.ExecuteScalar<int>("SELECT count(*) FROM operations WHERE patient=? AND kind='visits' AND status NOT IN ('DISCHARGED','TRANSFERRED','REFERRED','CANCELLED')", e.Patient) == 0, "Patient has an open visit.");
                    Require(c.ExecuteScalar<int>("SELECT count(*) FROM admissions WHERE patient_id=? AND status='Admitted'", e.Patient) == 0, "Patient is admitted.");
                    Require(c.ExecuteScalar<int>("SELECT count(*) FROM appointments WHERE patient_id=? AND status='Scheduled'", e.Patient) == 0, "Resolve appointments first.");
                    Require(c.ExecuteScalar<int>("SELECT count(*) FROM invoice_balances WHERE patient_id=? AND status IN ('Partial','Unpaid')", e.Patient) == 0, "Outstanding payments remain.");
                }
                break;
            case "visits":
                if (action == "Create")
                    Require(c.ExecuteScalar<int>("SELECT count(*) FROM operations WHERE patient=? AND kind='visits' AND status NOT IN ('CANCELLED','DISCHARGED','TRANSFERRED','REFERRED')", e.Patient) == 0, "Patient already has an open visit.");
                if (e.Get("Type") == "Emergency") Require(e.Get("Priority") != "Routine", "Choose emergency priority.");
                if (action is "Disposition" or "Close") CheckComplete(c, e.Id);
                if (action == "Close")
                {
                    if (e.Get("Outcome") != "Discharged") Require(e.Get("Destination") != "", "Enter a destination.");
                    e.Status = e.Get("Outcome").ToUpperInvariant();
                }
                break;
            case "triage":
                Require(v!.Status == "WAITING_TRIAGE", "Visit has already been assessed.");
                Require(e.Num("SpO2") <= 100 && e.Num("Height cm") >= 1 && e.Num("Systolic") > e.Num("Diastolic"), "Check oxygen saturation, height and blood pressure.");
                e.Set("BMI", Math.Round(10000 * e.Num("Weight kg") / e.Num("Height cm") / e.Num("Height cm"), 2));
                break;
            case "consultations":
                if (action == "Amend") Require(e.Owner == u.UserId, "Only the signing doctor can amend this record.");
                e.Set("Age", InputValidator.CalculateAge(c.ExecuteScalar<string>("SELECT date_of_birth FROM patients WHERE patient_id=?", e.Patient)!));
                e.Set("Sex", c.ExecuteScalar<string>("SELECT gender FROM patients WHERE patient_id=?", e.Patient)!);
                break;
            case "templates":
                var keys = e.Get("Measurements").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Require(keys.Length is > 0 and <= 50 && keys.Distinct().Count() == keys.Length, "Use one distinct measurement per line.");
                break;
            case "lab":
                if (action == "Create") e.Set("Measurements", Read(c, "templates", e.Int("Template")).Get("Measurements"));
                if (action == "Collect") unique("Specimen ID");
                if (action == "Record results")
                {
                    var values = JsonSerializer.Deserialize<Dictionary<string, string>>(e.Get("Results"));
                    var lines = e.Get("Measurements").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    Require(values?.Count == lines.Length && lines.All(k => !string.IsNullOrWhiteSpace(values.GetValueOrDefault(k))), "Complete every measurement.");
                    e.Set("Entered by", u.Username);
                }
                if (action == "Verify")
                {
                    Require(u.Username != e.Get("Entered by"), "A second laboratory professional must verify these results.");
                    e.Set("Verified by", u.Username);
                }
                break;
            case "stays":
                if (action == "Create") Require(!Pending(c, v!.Id, "stays"), "An admission already exists.");
                if (action == "Allocate")
                {
                    var bed = Read(c, "beds", e.Int("Bed"));
                    Require(c.ExecuteScalar<int>("SELECT COUNT(*) FROM admissions WHERE patient_id=? AND status='Admitted'", e.Patient) == 0, "Patient already admitted.");
                    bed.Status = "Occupied";
                    Save(c, bed, u, "Allocate");
                    c.ExecuteNonQuery("""
                        INSERT INTO admissions(admission_code,patient_id,doctor_id,department_id,ward_room,admission_date,diagnosis_summary,status)
                        SELECT ?,?,doctor_id,department_id,?,?,?,'Admitted' FROM doctors WHERE doctor_id=?
                        """, "STAY-" + e.Id, e.Patient, bed.Get("Ward name") + " / " + bed.Get("Bed number"), today, e.Get("Diagnosis"), e.Int("Attending doctor"));
                    e.Admission = (int)c.LastInsertRowId();
                    e.Set("Admitted", DateTime.Now.ToString("s"));
                }
                if (action is "Prepare discharge" or "Clear" or "Release") CheckComplete(c, v!.Id, true);
                if (action is "Clear" or "Release")
                    Require(c.ExecuteScalar<int>("SELECT COUNT(*) FROM invoice_balances WHERE status NOT IN ('Cancelled','Paid') AND (admission_id=? OR bill_id IN (SELECT bill FROM operations WHERE visit=?))", e.Admission, v!.Id) == 0, "Outstanding encounter invoices remain.");
                if (action == "Release")
                {
                    var bed = Read(c, "beds", e.Int("Bed"));
                    bed.Status = "Cleaning";
                    Save(c, bed, u, "Release");
                    e.Set("Discharged", DateTime.Now.ToString("s"));
                    c.ExecuteNonQuery("UPDATE operations SET status='Discharged' WHERE id=?", e.Id);
                    c.ExecuteNonQuery("UPDATE admissions SET status='Discharged',discharge_date=? WHERE admission_id=?", today, e.Admission);
                }
                break;
            case "surgery":
                Require(string.CompareOrdinal(e.Get("Start"), e.Get("End")) < 0, "Check procedure times.");
                Require(c.ExecuteScalar<int>("""
                    SELECT count(*) FROM operations WHERE kind='surgery' AND id<>?
                    AND (json_extract(fields,'$.Room')=? COLLATE NOCASE OR json_extract(fields,'$.Chief surgeon')=?)
                    AND json_extract(fields,'$.Start')<? AND json_extract(fields,'$.End')>?
                    """, e.Id, e.Get("Room"), e.Get("Chief surgeon"), e.Get("End"), e.Get("Start")) == 0, "Room or surgeon already booked.");
                var net = e.Fields.Keys.Where(k => k.EndsWith(" fee")).Sum(e.Num) - e.Num("Discount");
                Require(net >= 0 && e.Num("VAT percent") <= 100, "Check discount and VAT.");
                e.Set("Total", Math.Round(net * (1 + e.Num("VAT percent") / 100), 2));
                if (action == "Complete" && e.Num("Total") > 0) Invoice(c, e, e.Get("Procedure"), e.Num("Total"));
                break;
            case "beds": unique("Bed number"); break;
            case "blood":
                unique("Unit ID");
                if (action != "Discard") Require(string.CompareOrdinal(e.Get("Expiry"), today) >= 0, "Unit expired.");
                if (action == "Create") Require(e.Get("Blood group") == Read(c, "donors", e.Int("Donor")).Get("Blood group"), "Check donor group.");
                break;
            case "dependents":
                Require(string.CompareOrdinal(e.Get("Date of birth"), today) <= 0, "Check date of birth.");
                break;
            case "referrals":
            case "requestsMedical":
                if (action == "Approve")
                {
                    e.Set("Approved by", u.FullName);
                    e.Set("Approved on", today);
                }
                if (e.Kind == "referrals") break;
                if (action == "Create" && e.Get("For") == "Self") Require(e.Get("Dependent") == "", "Remove the dependent for a personal request.");
                if (e.Get("For") == "Family" && action is "Create" or "Approve")
                {
                    Require(e.Get("Dependent") != "", "Select an approved dependent.");
                    var dependent = Read(c, "dependents", e.Int("Dependent"));
                    if (dependent.Owner != (e.Owner == 0 ? u.UserId : e.Owner) || dependent.Status != "Active") throw new UnauthorizedAccessException();
                }
                e.Patient = c.ExecuteScalar<int?>("SELECT patient_id FROM users WHERE user_id=?", e.Owner == 0 ? u.UserId : e.Owner);
                break;
            case "adjustments": Adjust(c, e); break;
            case "charges":
                var service = Read(c, "services", e.Int("Service"));
                e.Set("Unit price", service.Get("Unit price"));
                Invoice(c, e, service.Get("Service"), service.Num("Unit price") * e.Int("Quantity"));
                break;
            case "expenses":
                if (u.Role == "Pharmacist" && e.Get("Department") != "Pharmacy") throw new UnauthorizedAccessException();
                break;
            case "messages":
                Require(action == "Create", "Use the message dispatcher.");
                Require(e.Get("Channel") == "Email" ? System.Net.Mail.MailAddress.TryCreate(e.Get("Recipient"), out var addr) && addr.Address == e.Get("Recipient") :
                    System.Text.RegularExpressions.Regex.IsMatch(e.Get("Recipient"), @"^\+[1-9][0-9]{6,14}$"), "Enter an email address or international phone number.");
                break;
            case "settings":
                if (e.Status == "Active") Require(c.ExecuteScalar<int>("SELECT count(*) FROM operations WHERE kind='settings' AND status='Active' AND id<>?", e.Id) == 0, "Edit the active settings.");
                break;
            default: Stock(c, e, action, u); break;
        }
    }

    private static void Invoice(SqliteConnection c, Entry e, string description, decimal amount)
    {
        amount = Math.Round(amount, 2);
        Require(amount > 0, "Charge must be positive.");
        string code = "INV-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        c.ExecuteNonQuery("INSERT INTO billing(invoice_number,patient_id,service_description,service_charges,notes) VALUES(?,?,?,?,?)", code, e.Patient, description, amount, e.Visit.HasValue ? "Visit #" + e.Visit : e.Kind);
        e.Bill = (int)c.LastInsertRowId();
        e.Set("Invoice", code);
        e.Set("Total", amount);
    }
}
