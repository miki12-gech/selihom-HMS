using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    internal UserSessionInfo NetworkActor(UserSessionInfo root)
    {
        if (root.Role != Super) throw new UnauthorizedAccessException();
        _db.ExecuteNonQuery("INSERT OR IGNORE INTO users(username,password_hash,full_name,role,access_role,is_active) VALUES('network','',?,'Administrator',?,0)", root.FullName, Super);
        return root with { UserId = _db.ExecuteScalar<int>("SELECT user_id FROM users WHERE access_role=?", Super) };
    }

    internal object Overview(UserSessionInfo user)
    {
        string role = Role(user.Role);
        var totals = new Dictionary<string, decimal>();
        if (Allowed(Front, role))
        {
            totals["Patients"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM patients");
            totals["Registered today"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM patients WHERE date(registered_at,'localtime')=date('now','localtime')");
            totals["Appointments today"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM appointments WHERE appointment_date=date('now','localtime')");
            totals["Awaiting confirmation"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM appointments WHERE confirmation='Pending Confirmation'");
            totals["Awaiting triage"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM operations WHERE status='WAITING_TRIAGE'");
            totals["Emergency"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM operations WHERE kind='visits' AND json_extract(fields,'$.Type')='Emergency' AND status NOT IN ('CANCELLED','DISCHARGED','REFERRED','TRANSFERRED')");
        }
        if (Allowed(Lab, role)) totals["Pending lab"] = _db.ExecuteScalar<int>("SELECT COUNT(*) FROM operations WHERE kind='lab' AND status IN ('Ordered','Collected','Draft')");
        if (Allowed(Finance + "|Cashier|Auditor", role))
        {
            totals["Collected today"] = _db.ExecuteScalar<decimal>("SELECT SUM(amount) FROM payment_ledger WHERE payment_date=date('now','localtime')");
            totals["Unpaid invoices"] = _db.ExecuteScalar<int>("SELECT count(*) FROM invoice_balances WHERE status NOT IN ('Cancelled','Paid')");
            totals["Collection %"] = _db.ExecuteScalar<decimal>("SELECT round(sum(amount_paid)*100/sum(service_charges),1) FROM invoice_balances");
        }
        return totals;
    }

    internal int PatientFor(UserSessionInfo u)
    {
        if (u.Role is not ("Patient" or "Employee")) throw new UnauthorizedAccessException();
        int patient = _db.ExecuteScalar<int>("SELECT patient_id FROM users WHERE user_id=?", u.UserId);
        Require(patient > 0, "Account is not linked to a patient.");
        return patient;
    }

    internal object Personal(UserSessionInfo u)
    {
        int id = PatientFor(u);
        var data = GetPatientDetails(id);
        var results = _db.Query(SelectEntries + " WHERE o.patient=? AND o.kind IN ('lab','imaging') AND o.status IN ('Verified','Reviewed')", MapEntry, id);
        var payments = _db.Query("""
            SELECT b.invoice_number,p.amount,p.payment_date,p.payment_method FROM payment_ledger p
            JOIN billing b ON b.bill_id=p.bill_id WHERE b.patient_id=? ORDER BY p.created_at DESC
            """, r => new { invoice = r.GetString(0), amount = r.GetDecimal(1), date = r.GetString(2), method = r.GetString(3) }, id);
        return new { data.Appointments, data.Bills, results, payments, doctors = ListDoctors(status: "Active").Select(d => new { d.DoctorId, d.FullName, d.ScheduleDays }) };
    }

    internal void Book(UserSessionInfo u, Command input)
    {
        int pid = PatientFor(u);
        Require(int.TryParse(input.Need("Doctor"), out var id), "Choose a doctor.");
        var d = GetDoctor(id) ?? throw new NotFoundException("Doctor unavailable.");
        Require(d.Status == "Active" && string.CompareOrdinal(input.Need("Date"), DateTime.Today.ToString("yyyy-MM-dd")) >= 0, "Select a future appointment.");
        Require(Availability(id, input.Need("Date")).Contains(input.Need("Time")) &&
            DateTime.TryParseExact(input.Need("Date") + " " + input.Need("Time"), "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when) &&
            when > DateTime.Now, "Select an available future appointment.");
        CreateAppointment(new AppointmentInput { PatientId = pid, DoctorId = id, DepartmentId = d.DepartmentId, AppointmentDate = input.Need("Date"), AppointmentTime = input.Need("Time"), Reason = input.Need("Reason"), Status = "Pending Confirmation" });
        Audit(u, "Request appointment", pid.ToString());
    }

    internal object Profile(UserSessionInfo u) => _db.QuerySingle("SELECT email,phone FROM users WHERE user_id=?", r => new { email = r.GetString(0), phone = r.GetString(1) }, u.UserId)!;

    internal object PublicInfo()
    {
        var settings = _db.QuerySingle(SelectEntries + " WHERE kind='settings' AND o.status='Active' LIMIT 1", MapEntry);
        return new { settings = settings?.Fields, departments = ListDepartments().Select(d => d.Name) };
    }

    internal object History(int patient, UserSessionInfo u)
    {
        if (!Allowed(Front, u.Role)) throw new UnauthorizedAccessException();
        return _db.Query(SelectEntries + " WHERE o.patient=? ORDER BY o.id DESC", MapEntry, patient)
            .Where(e => Allowed(Modules[e.Kind].Readers, u.Role) && Visible(e, u));
    }
}
