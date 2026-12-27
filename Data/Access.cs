using HospitalManagementSystem.Models;
using System.Text.Json;
using System.Collections.Concurrent;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    private void Migrate()
    {
        _db.RunInTransaction(c =>
        {
            c.ExecuteScript("CREATE TABLE IF NOT EXISTS migrations(version INTEGER PRIMARY KEY);");
            var assembly = typeof(HospitalRepository).Assembly;
            foreach (var script in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order())
            {
                int version = int.Parse(script.Split('.')[^2].Split('_')[0]);
                if (c.ExecuteScalar<int>("SELECT COUNT(*) FROM migrations WHERE version=?", version) > 0) continue;
                using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
                c.ExecuteScript(reader.ReadToEnd());
                c.ExecuteNonQuery("INSERT INTO migrations VALUES(?)", version);
            }
        });
    }

    private static string BookingState(string status) => status switch
    {
        "Confirmed" or "Pending Confirmation" => "Scheduled",
        "Declined" => "Cancelled",
        _ => status
    };

    private static string Confirmation(string status) => status == BookingState(status) ? "" : status;

    private void CheckIdentity(string name, string dob, string phone, int id)
    {
        if (_db.ExecuteScalar<int>("SELECT COUNT(*) FROM patients WHERE full_name=?1 COLLATE NOCASE AND date_of_birth=?2 AND phone=?3 AND patient_id<>?4", name, dob, phone, id) > 0)
            throw new ConflictException("A patient with this name, birth date and phone already exists. Check the directory.");
    }

    internal const string Super = "Super Administrator", Admin = "Administrator";
    internal static readonly string[] Roles = [Admin, "Receptionist","Doctor","Nurse","Laboratorist","Pharmacist","Storeman","Accountant",
        "Cashier","Radiologist","Radiology Technician","Surgeon","Anesthesiologist","Laboratory Supervisor","Head Nurse","Ward Nurse",
        "Admission Officer","Blood Bank Officer","Procurement Officer","Insurance Officer","HR Officer","Medical Records Officer",
        "Medical Director","IT Administrator","Auditor","Patient"];

    internal static string Role(string role) => role switch
    {
        Super => Admin,
        "Billing Clerk" => "Accountant",
        "Ward Nurse" or "Head Nurse" => "Nurse",
        "Surgeon" => "Doctor",
        "Laboratory Supervisor" => "Laboratorist",
        _ => role
    };

    internal static bool Allowed(string roles, string role) => roles == "*" || roles.Split('|').Contains(Role(role));

    internal static bool CanUse(string resource, string role, bool write)
    {
        string r = Role(role);
        return resource switch
        {
            "dashboard" or "reports" => r == Admin,
            "patients" => r is Admin or "Receptionist" or "Doctor" || !write && r is "Nurse" or "Medical Records Officer" or "Medical Director" or "Accountant" or "Cashier" or "Admission Officer",
            "doctors" or "departments" => r == Admin || !write && r is "Receptionist" or "Doctor" or "Nurse" or "Admission Officer",
            "appointments" => r is Admin or "Receptionist" or "Doctor" || !write && r == "Nurse",
            "admissions" => r is Admin or "Admission Officer" || !write && r is "Doctor" or "Nurse",
            "billing" => r is Admin or "Accountant" or "Cashier" || !write && r is "Receptionist" or "Auditor",
            _ => false
        };
    }

    internal int Revision(int id) => _db.ExecuteScalar<int>("SELECT revision FROM users WHERE user_id=?1 AND is_active=1", id);

    internal void Bootstrap()
    {
        var password = Environment.GetEnvironmentVariable("HMS_NETWORK_PASSWORD");
        if (string.IsNullOrWhiteSpace(password) || _db.ExecuteScalar<int>("SELECT count(*) FROM users WHERE access_role=?1", Super) > 0) return;
        Require(password.Length >= 12, "HMS_NETWORK_PASSWORD requires at least 12 characters.");
        _db.ExecuteNonQuery("INSERT INTO users(username,password_hash,full_name,role,access_role) VALUES('network',?1,'Network administrator','Administrator',?2)", PasswordHasher.Hash(password), Super);
    }

    private readonly ConcurrentDictionary<int, HospitalRepository> _branches = new();
    internal HospitalRepository Branch(int id)
    {
        if (id == 0) return this;
        var key = _db.ExecuteScalar<string>("SELECT file_key FROM branches WHERE id=?1 AND active=1", id);
        if (key == null || !Guid.TryParseExact(key, "N", out _)) throw new UnauthorizedAccessException();
        var file = DatabasePath + "." + key + ".db";
        if (!File.Exists(file)) throw new ConflictException("Branch database unavailable. Restore the hospital backup.");
        return _branches.GetOrAdd(id, _ => new HospitalRepository(file, false));
    }

    internal object Hospitals(bool all) => _db.Query("SELECT id,name,email,phone,address,active FROM branches WHERE active=1 OR ?1 ORDER BY name",
        r => new { id = r.GetInt32(0), name = r.GetString(1), email = r.GetString(2), phone = r.GetString(3), address = r.GetString(4), active = r.GetInt32(5) == 1 }, all);

    internal void Hospital(Command input, UserSessionInfo user)
    {
        if (user.Role != Super) throw new UnauthorizedAccessException();
        _db.RunInTransaction(c =>
        {
            if (input.Action == "Create")
            {
                Require(input.Need("Password").Length is >= 10 and <= 128 && !string.IsNullOrWhiteSpace(input.Need("Password")), "Use a password of 10–128 characters.");
                Require(input.Need("Username").ToLowerInvariant() != "network" && input.Need("Full name") != "" && System.Net.Mail.MailAddress.TryCreate(input.Need("Email"), out var addr) && addr.Address == input.Need("Email"), "Check the email and administrator details.");
                var key = Guid.NewGuid().ToString("N");
                c.ExecuteNonQuery("INSERT INTO branches(name,email,phone,address,file_key) VALUES(?,?,?,?,?)", input.Need("Name"), input.Need("Email"), input.Need("Phone"), input.Need("Address"), key);
                var branch = new HospitalRepository(DatabasePath + "." + key + ".db", false);
                branch.AddUser(input, Admin, false);
            }
            else
            {
                Require(input.Id > 0, "Choose a branch.");
                if (input.Action == "Edit")
                    c.ExecuteNonQuery("UPDATE branches SET name=?,email=?,phone=?,address=? WHERE id=?", input.Need("Name"), input.Need("Email"), input.Need("Phone"), input.Need("Address"), input.Id);
                else
                {
                    Require(input.Action is "Stop" or "Reactivate", "Invalid action.");
                    c.ExecuteNonQuery("UPDATE branches SET active=? WHERE id=?", input.Action == "Reactivate", input.Id);
                }
            }
            Log(c, user, "Hospital " + input.Action, input.Action == "Create" ? c.LastInsertRowId() : input.Id);
        });
    }

    internal object Staff(UserSessionInfo user)
    {
        if (Role(user.Role) != Admin) throw new UnauthorizedAccessException();
        return _db.Query("""
            SELECT user_id,username,full_name,coalesce(access_role,role),email,phone,employee_number,approval,department_id,doctor_id,patient_id
            FROM users WHERE coalesce(access_role,role)<>? ORDER BY user_id DESC
            """, r => new
        {
            id = r.GetInt32(0),
            username = r.GetString(1),
            name = r.GetString(2),
            role = r.GetString(3),
            email = r.GetString(4),
            phone = r.GetString(5),
            employee = r.GetString(6),
            status = r.GetString(7),
            department = r.GetString(8),
            doctor = r.GetString(9),
            patient = r.GetString(10)
        }, Super);
    }

    private static string Password(Command input)
    {
        string value = input.Need("Password");
        Require(!string.IsNullOrWhiteSpace(value) && value.Length is >= 10 and <= 128, "Use a password of 10–128 characters.");
        return PasswordHasher.Hash(value);
    }

    internal void AddUser(Command input, string role, bool pending, UserSessionInfo? actor = null)
    {
        Require(pending ? role == "Employee" : Roles.Contains(role), "Unknown role.");
        var email = input.Need("Email");
        Require(System.Net.Mail.MailAddress.TryCreate(email, out var addr) && addr.Address == email, "Invalid email.");
        var username = input.Need("Username");
        Require(!username.Equals("network", StringComparison.OrdinalIgnoreCase), "Reserved username.");
        if (pending) Require(input.Need("Password") == input.Need("Confirm password"), "Passwords do not match.");
        var hash = Password(input);
        var doctor = Role(role) == "Doctor" ? input.Need("Doctor") : null;
        var patient = role == "Patient" ? input.Need("Patient") : null;
        _db.RunInTransaction(c =>
        {
            c.ExecuteNonQuery("""
                INSERT INTO users(username,password_hash,full_name,role,access_role,is_active,department_id,doctor_id,patient_id,email,phone,employee_number,approval)
                VALUES(?,?,?,'Receptionist',?,?,nullif(?,''),?,?,?,?,?,?)
                """, username, hash, input.Need("Full name"), role, !pending, pending ? "" : input.Get("Department"), doctor, patient, email,
                input.Need("Phone"), pending ? input.Need("Employee ID") : null, pending ? "Pending" : "Active");
            Log(c, actor, "Register " + role, c.LastInsertRowId());
        });
    }

    internal void Account(Command input, UserSessionInfo user)
    {
        bool self = input.Action == "Profile";
        if (!self && Role(user.Role) != Admin) throw new UnauthorizedAccessException();
        if (input.Action == "Create")
        {
            var role = input.Need("Role");
            if (role == Admin && user.Role != Super) throw new UnauthorizedAccessException();
            AddUser(input, role, false, user);
            return;
        }
        _db.RunInTransaction(c =>
        {
            int id = self ? user.UserId : input.Id;
            var role = c.ExecuteScalar<string>("SELECT coalesce(access_role,role) FROM users WHERE user_id=?", id);
            if (role == null || !self && (role == Super || role == Admin && user.Role != Super || id == user.UserId)) throw new UnauthorizedAccessException();
            switch (input.Action)
            {
                case "Profile":
                    if (user.Role == Super && Revision(id) == 0) throw new ValidationException("Edit your network profile from the main hospital.");
                    Require(PasswordHasher.Verify(input.Need("Current password"), c.ExecuteScalar<string>("SELECT password_hash FROM users WHERE user_id=?", id)!), "Incorrect password.");
                    c.ExecuteNonQuery("UPDATE users SET full_name=?,email=?,phone=? WHERE user_id=?", input.Need("Full name"), input.Get("Email"), input.Get("Phone"), id);
                    if (input.Get("Password") != "") goto case "Reset password";
                    break;
                case "Reset password":
                    c.ExecuteNonQuery("UPDATE users SET password_hash=?,revision=revision+1 WHERE user_id=?", Password(input), id);
                    break;
                case "Assign role":
                    var next = input.Need("Role");
                    if (role is "Patient" or "Employee" || next == "Patient" || !Roles.Contains(next) || next == Admin && user.Role != Super) throw new UnauthorizedAccessException();
                    c.ExecuteNonQuery("UPDATE users SET access_role=?,department_id=nullif(?,''),doctor_id=?,revision=revision+1 WHERE user_id=?", next, input.Get("Department"),
                        Role(next) == "Doctor" ? input.Need("Doctor") : null, id);
                    break;
                case "Activate":
                case "Deactivate":
                case "Reject":
                    bool active = input.Action == "Activate";
                    if (role == "Employee" && active)
                    {
                        var patient = input.Need("Patient");
                        Require(c.ExecuteScalar<int>("SELECT count(*) FROM users WHERE patient_id=? AND user_id<>? AND access_role='Employee'", patient, id) == 0, "Patient already linked to an employee.");
                        c.ExecuteNonQuery("UPDATE users SET patient_id=coalesce(patient_id,?) WHERE user_id=?", patient, id);
                    }
                    c.ExecuteNonQuery("UPDATE users SET is_active=?,approval=?,revision=revision+1 WHERE user_id=?", active, active ? "Active" : input.Action == "Reject" ? "Rejected" : "Inactive", id);
                    break;
                default: throw new ValidationException("Unknown account action.");
            }
            Log(c, user, input.Action, id);
        });
    }

    internal void Audit(UserSessionInfo user, string action, string path) => _db.RunInTransaction(c => Log(c, user, action, path));
    private static void Log(SqliteConnection c, UserSessionInfo? user, string action, object id, object? snapshot = null) =>
        c.ExecuteNonQuery("INSERT INTO activity(actor,event,subject,snapshot) VALUES(?,?,?,?)", user?.Username ?? "Registration", action, id, snapshot == null ? null : JsonSerializer.Serialize(snapshot));

    internal object AuditTrail(UserSessionInfo user)
    {
        if (Role(user.Role) is not (Admin or "Auditor")) throw new UnauthorizedAccessException();
        return _db.Query("SELECT id,actor,event,subject,created FROM activity ORDER BY id DESC LIMIT 1000", r => new { id = r.GetInt32(0), actor = r.GetString(1), action = r.GetString(2), subject = r.GetString(3), created = r.GetString(4) });
    }
}
