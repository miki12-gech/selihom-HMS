using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    private static void Stock(SqliteConnection c, Entry e, string action, UserSessionInfo u)
    {
        void CheckExpiry(Entry batch) => Require(string.CompareOrdinal(batch.Get("Expiry"), DateTime.Today.ToString("yyyy-MM-dd")) >= 0, "Batch expired.");
        void Move(Entry batch, int delta, string reason)
        {
            var log = new Entry { Kind = "movements", Status = "Posted" };
            log.Set("Department", batch.Kind switch { "central" => "Storeman", "pharmacy" => "Pharmacist", _ => "Laboratorist" });
            log.Set("Item", batch.Get("Item name"));
            log.Set("Batch", batch.Get("Batch"));
            log.Set("Change", delta);
            log.Set("Balance", batch.Get("Quantity"));
            log.Set("Reason", reason);
            Save(c, log, u, reason);
        }
        void Take(Entry batch, int qty, string reason)
        {
            CheckExpiry(batch);
            int left = batch.Int("Quantity") - qty;
            Require(left >= 0, "Insufficient stock.");
            batch.Set("Quantity", left);
            if (left == 0) batch.Status = "Depleted";
            Save(c, batch, u, reason);
            Move(batch, -qty, reason);
        }
        void Receive(Entry source, string kind, int qty)
        {
            var batch = new Entry { Kind = kind, Status = "Available" };
            foreach (string key in new[] { "Item", "Item name", "Batch", "Expiry", "Unit price" }) batch.Set(key, source.Get(key));
            batch.Set("Quantity", qty);
            CheckExpiry(batch);
            Save(c, batch, u, "Receive");
            Move(batch, qty, "Receipt #" + e.Id);
        }
        switch (e.Kind)
        {
            case "central":
            case "pharmacy":
                if (action == "Archive") break;
                if (action == "Write off")
                {
                    int removed = e.Int("Removed quantity");
                    Require(removed <= e.Int("Quantity"), "Insufficient stock.");
                    e.Set("Quantity", e.Int("Quantity") - removed);
                    if (e.Int("Quantity") == 0) e.Status = "Depleted";
                    Move(e, -removed, e.Get("Reason"));
                    break;
                }
                CheckExpiry(e);
                if (action == "Receive")
                {
                    int addition = e.Int("Received quantity");
                    Require(e.Int("Quantity") + addition <= 10000000, "Batch capacity exceeded.");
                    e.Set("Quantity", e.Int("Quantity") + addition);
                    Move(e, addition, e.Get("Receipt reference"));
                }
                else if (action == "Create") Move(e, e.Int("Quantity"), "Opening stock");
                break;
            case "purchases":
                e.Set("Total", e.Int("Quantity") * e.Num("Unit price"));
                if (action == "Receive") Receive(e, "central", e.Int("Quantity"));
                break;
            case "requests":
                var central = Read(c, "central", e.Int("Central batch"));
                if (action == "Create")
                {
                    CheckExpiry(central);
                    e.Set("Department", Role(u.Role));
                    Require(e.Int("Quantity") <= central.Int("Quantity"), "Request exceeds available stock.");
                }
                if (action == "Ship")
                {
                    Require(e.Int("Approved quantity") <= e.Int("Quantity"), "Cannot ship more than requested.");
                    Take(central, e.Int("Approved quantity"), "Dispatch #" + e.Id);
                }
                if (action == "Accept") Receive(central, e.Get("Department") == "Pharmacist" ? "pharmacy" : "supplies", e.Int("Approved quantity"));
                break;
            case "prescriptions":
            case "sales":
            case "issues":
                if (action == "Cancel") break;
                if (e.Get("Source") == "External")
                {
                    Require(e.Get("External medicine") != "" && e.Get("Medicine") == "", "Enter only the external medicine.");
                    e.Status = "External";
                    break;
                }
                Require(e.Get("Medicine") != "", "Select an internal batch.");
                var pharmacy = Read(c, "pharmacy", e.Int("Medicine"));
                CheckExpiry(pharmacy);
                int qty = e.Int("Quantity");
                Require(qty <= pharmacy.Int("Quantity"), "Insufficient pharmacy stock.");
                if (e.Kind == "prescriptions" && action == "Create") break;
                Take(pharmacy, qty, e.Kind);
                e.Set("Unit price", pharmacy.Get("Unit price"));
                if (e.Kind != "issues") Invoice(c, e, "Pharmacy · " + pharmacy.Get("Item name") + " × " + qty, pharmacy.Num("Unit price") * qty - e.Num("Discount"));
                break;
        }
    }
}
