using HospitalManagementSystem.Models;
using System.Text.Json;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HospitalManagementSystem.Data;

internal sealed class Entry
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public int? Patient { get; set; }
    public int? Visit { get; set; }
    public int? Bill { get; set; }
    public int? Admission { get; set; }
    public int Owner { get; set; }
    public Dictionary<string, string> Fields { get; set; } = new();
    public string Created { get; set; } = "";
    public int Version { get; set; }
    public string Author { get; set; } = "";
    public string Name { get; set; } = "";
    public string Payment { get; set; } = "";
    public string Get(string key) => Fields.GetValueOrDefault(key) ?? "";
    public int Int(string key) => int.Parse(Get(key), CultureInfo.InvariantCulture);
    public decimal Num(string key) => Get(key) == "" ? 0 : decimal.Parse(Get(key), CultureInfo.InvariantCulture);
    public void Set(string key, object value) => Fields[key] = Convert.ToString(value, CultureInfo.InvariantCulture)!;
}

public sealed partial class HospitalRepository
{
    private const string SelectEntries = """
        SELECT o.id,o.kind,o.status,o.patient,o.visit,o.bill,o.admission,o.owner,o.fields,o.created,o.version,
          u.full_name, p.patient_code||' · '||p.full_name,b.status
        FROM operations o JOIN users u ON o.owner=u.user_id LEFT JOIN patients p ON o.patient=p.patient_id
        LEFT JOIN invoice_balances b ON b.bill_id=o.bill
        """;
    private static Entry MapEntry(SqliteRow r) => new()
    {
        Id = r.GetInt32(0),
        Kind = r.GetString(1),
        Status = r.GetString(2),
        Patient = r.GetNullableInt32(3),
        Visit = r.GetNullableInt32(4),
        Bill = r.GetNullableInt32(5),
        Admission = r.GetNullableInt32(6),
        Owner = r.GetInt32(7),
        Fields = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(8))!,
        Created = r.GetString(9),
        Version = r.GetInt32(10),
        Author = r.GetString(11),
        Name = r.GetString(12),
        Payment = r.GetString(13)
    };
    private static Entry Read(SqliteConnection c, string kind, int id) =>
        c.QuerySingle(SelectEntries + " WHERE o.kind=? AND o.id=?", MapEntry, kind, id) ?? throw new NotFoundException("Record unavailable.");

    private static void Save(SqliteConnection c, Entry e, UserSessionInfo u, string action)
    {
        if (e.Kind is "lab" or "imaging" or "surgery" or "blood" or "stays" or "prescriptions" or "requests")
            e.Set(action + " by", u.Username);
        var json = JsonSerializer.Serialize(e.Fields);
        if (e.Id == 0)
        {
            e.Owner = u.UserId;
            c.ExecuteNonQuery("INSERT INTO operations(kind,status,patient,visit,bill,admission,owner,fields) VALUES(?,?,?,?,?,?,?,?)", e.Kind, e.Status, e.Patient, e.Visit, e.Bill, e.Admission, e.Owner, json);
            e.Id = (int)c.LastInsertRowId();
            e.Version = 1;
        }
        else
        {
            c.ExecuteNonQuery("UPDATE operations SET status=?,patient=?,visit=?,bill=?,admission=?,fields=?,version=version+1 WHERE id=?", e.Status, e.Patient, e.Visit, e.Bill, e.Admission, json, e.Id);
            e.Version++;
        }
        Log(c, u, e.Kind + " " + action, e.Id, e);
    }

    private static bool Open(string status) => status is not ("DISCHARGED" or "TRANSFERRED" or "REFERRED" or "CANCELLED");
    private static Module Access(string kind, UserSessionInfo user)
    {
        if (!Modules.TryGetValue(kind, out var m) || !Allowed(m.Readers, user.Role)) throw new UnauthorizedAccessException();
        return m;
    }
    private static bool Visible(Entry e, UserSessionInfo u, bool redact = true)
    {
        if (e.Kind is "requestsMedical" or "dependents" && u.Role == "Employee")
        {
            if (redact && e.Kind == "requestsMedical")
            {
                e.Fields.Remove("External bill number");
                e.Fields.Remove("Settlement reference");
                e.Fields.Remove("Feedback");
            }
            return e.Owner == u.UserId;
        }
        if (e.Kind is "requests" or "movements" && Role(u.Role) is "Laboratorist" or "Pharmacist")
            return e.Get("Department") == Role(u.Role);
        if (e.Kind == "expenses" && u.Role == "Pharmacist") return e.Get("Department") == "Pharmacy";
        if (redact && e.Kind == "visits" && Role(u.Role) is "Receptionist" or "Admission Officer")
        {
            foreach (var field in new[] { "Treatment", "Medication", "Follow up", "Observations" }) e.Fields.Remove(field);
        }
        if (e.Kind == "notices" && Role(u.Role) != Admin) return e.Status == "Active";
        if (redact && e.Kind is "lab" or "imaging" && Role(u.Role) is "Doctor" or "Nurse" && e.Status == "Draft")
        {
            e.Fields.Remove("Results");
            e.Fields.Remove("Findings");
        }
        return true;
    }

    internal List<Entry> Records(string kind, UserSessionInfo user, int patient = 0)
    {
        Access(kind, user);
        return _db.Query(SelectEntries + " WHERE o.kind=? AND (?=0 OR o.patient=?) ORDER BY o.id DESC", MapEntry, kind, patient, patient)
            .Where(e => Visible(e, user)).ToList();
    }

    internal record Choice(int Id, string Label, decimal? Price = null);
    private static readonly Dictionary<string, string> Choices = new()
    {
        ["patient"] = "SELECT patient_id,patient_code||' · '||full_name FROM active_patients",
        ["doctor"] = "SELECT doctor_id,full_name FROM doctors WHERE status='Active'",
        ["nurse"] = "SELECT user_id,full_name FROM users WHERE access_role IN ('Nurse','Ward Nurse','Head Nurse') AND is_active=1",
        ["department"] = "SELECT department_id,name FROM departments",
        ["invoice"] = "SELECT bill_id,invoice_number||' · '||service_description||' · paid '||amount_paid FROM billing WHERE cancelled=0",
        ["staff"] = "SELECT user_id,full_name FROM users WHERE is_active=1 AND coalesce(access_role,role) NOT IN ('Employee','Patient')"
    };
    internal object Options(UserSessionInfo u)
    {
        var refs = Modules.Where(m => Allowed(m.Value.Readers, u.Role)).SelectMany(m => Actions(m.Value, u.Role))
            .SelectMany(s => s.Fields.Split(',')).Where(f => f.Contains(":@")).Select(f => f.Split('@')[1]).ToHashSet();
        if (Role(u.Role) == Admin) refs.UnionWith(["patient", "department", "doctor"]);
        var options = new Dictionary<string, List<Choice>>();
        foreach (string key in refs)
        {
            if (Choices.TryGetValue(key, out var sql))
                options[key] = _db.Query(sql + " ORDER BY 2", r => new Choice(r.GetInt32(0), r.GetString(1)));
            else if (key == "visits" && !Allowed(Front, u.Role))
                options[key] = _db.Query(SelectEntries + " WHERE o.kind='visits'", MapEntry).Where(e => Open(e.Status)).Select(e => new Choice(e.Id, $"#{e.Id} {e.Name}")).ToList();
            else
                options[key] = Records(key, u).Where(e => key == "visits" ? Open(e.Status) : e.Status is "Available" or "Active")
                    .Where(e => key is not ("central" or "pharmacy") || string.CompareOrdinal(e.Get("Expiry"), DateTime.Today.ToString("yyyy-MM-dd")) >= 0)
                    .Select(e => new Choice(e.Id, $"#{e.Id} {e.Name} " + string.Join(" · ", e.Fields.Values.Where(v => v != "").Take(4)) +
                      (key == "visits" ? " · " + e.Status : key is "pharmacy" or "central" ? " · " + e.Get("Quantity") + " left · expires " + e.Get("Expiry") : "") +
                      (e.Get("Unit price") != "" ? " · $" + e.Get("Unit price") : ""), e.Get("Unit price") != "" ? e.Num("Unit price") : null)).ToList();
        }
        return options;
    }

    private static void ValidateFields(SqliteConnection c, Entry e, Command input, string fields)
    {
        foreach (var field in fields.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = field.Split(':');
            string key = parts[0].TrimEnd('?'), type = parts.Length > 1 ? parts[1] : "text";
            string v = parts[0].EndsWith('?') ? input.Get(key) : input.Need(key);
            Require(v.Length <= 4000 && !v.Contains('\0'), "Invalid " + key);
            e.Set(key, v);
            if (v == "") continue;
            if (type.StartsWith('@'))
            {
                string target = type[1..];
                Require(int.TryParse(v, out int id) && id > 0, "Select " + key);
                if (Choices.TryGetValue(target, out string? sql))
                {
                    var label = c.ExecuteScalar<string>("WITH choices(id,label) AS (" + sql + ") SELECT label FROM choices WHERE id=?", id);
                    Require(label != null, "Unavailable " + key);
                    if (target != "patient") e.Set(key + " name", label!);
                }
                else
                {
                    var linked = Read(c, target, id);
                    Require(target == "visits" ? Open(linked.Status) : linked.Status is "Active" or "Available", "Unavailable " + key);
                    if (target != "visits")
                    {
                        string label = target switch
                        {
                            "pharmacy" or "central" => linked.Get("Item name") + " · " + linked.Get("Batch"),
                            "templates" => linked.Get("Category") + " · " + linked.Get("Test"),
                            "beds" => linked.Get("Ward name") + " · " + linked.Get("Bed number"),
                            "services" => linked.Get("Service") + " · " + linked.Get("Group"),
                            _ => string.Join(" · ", linked.Fields.Values.Take(3).Where(t => t != ""))
                        };
                        e.Set(key + " name", label);
                    }
                }
                if (target == "patient") e.Patient = id;
                if (target == "visits") e.Visit = id;
            }
            else if (type.Contains('|')) Require(type.Split('|').Contains(v), "Invalid " + key);
            else Require(type switch
            {
                "integer" => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i is > 0 and <= 10000000,
                "number" or "amount" => decimal.TryParse(v, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                    && n <= 100000000 && n >= 0 && (type == "amount" ? decimal.Round(n, 2) == n : n > 0),
                "date" or "datetime-local" => DateTime.TryParseExact(v, type == "date" ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                "url" => Uri.TryCreate(v, UriKind.Absolute, out var url) && url.Scheme == "https",
                "email" => System.Net.Mail.MailAddress.TryCreate(v, out var mail) && mail.Address == v,
                "color" => Regex.IsMatch(v, "^#[0-9a-fA-F]{6}$"),
                _ => true
            }, "Invalid " + key);
        }
    }

    internal int Execute(string kind, Command input, UserSessionInfo user)
    {
        var m = Access(kind, user);
        var step = Actions(m, user.Role).FirstOrDefault(s => s.Name == input.Action) ?? throw new UnauthorizedAccessException();
        return _db.RunInTransaction(c =>
        {
            if (input.Items == null) return ExecuteLine(c, kind, input, user, step);
            Require(step.Name == "Create" && kind is "sales" or "prescriptions" or "charges" && input.Items.Count is > 0 and <= 30, "Invalid line items.");
            string shared = kind == "sales" ? "Patient" : "Visit";
            int first = 0;
            foreach (var fields in input.Items)
            {
                Require(fields != null && fields.GetValueOrDefault(shared) == input.Need(shared), "All items must have the same patient or visit.");
                int id = ExecuteLine(c, kind, new Command { Action = "Create", Fields = fields! }, user, step);
                if (first == 0) first = id;
            }
            return first;
        });
    }

    private static int ExecuteLine(SqliteConnection c, string kind, Command input, UserSessionInfo user, Step step)
    {
        bool create = step.Name == "Create";
        Entry e = create ? new() { Kind = kind } : Read(c, kind, input.Id);
        if (!create && !Visible(e, user, false)) throw new UnauthorizedAccessException();
        if (!create && (input.Version != e.Version || !(step.From == "*" ? Open(e.Status) : step.From.Split('|').Contains(e.Status))))
            throw new ConflictException("Record changed or action unavailable. Refresh and try again.");
        ValidateFields(c, e, input, step.Fields);
        if (step.To != "") e.Status = step.To;
        var visit = e.Visit.HasValue ? Read(c, "visits", e.Visit.Value) : null;
        if (visit != null)
        {
            e.Patient = visit.Patient;
            Require(Open(visit.Status) || step.Name is "Amend" or "Settle" or "Approve" or "Reject", "Visit closed.");
            if (create && kind != "triage") Require(visit.Status != "WAITING_TRIAGE", "Record triage first.");
        }
        if (e.Id == 0 && kind is "prescriptions" or "triage" or "consultations")
            e.Set("Allergies at entry", c.ExecuteScalar<string>("SELECT allergies FROM patients WHERE patient_id=?", e.Patient) ?? "");
        Apply(c, e, step.Name, user, visit);
        Save(c, e, user, step.Name);
        if (visit != null && step.Name != "Amend" && kind is "triage" or "consultations" or "lab" or "imaging" or "prescriptions" or "stays")
        {
            RefreshVisit(c, visit, kind, step.Name);
            Save(c, visit, user, kind + " " + step.Name);
        }
        return e.Id;
    }
}
