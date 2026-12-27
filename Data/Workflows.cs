using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

internal sealed class Command
{
    public List<Dictionary<string, string>>? Items { get; set; }
    public int Hospital { get; set; }
    public int Id { get; set; }
    public int Version { get; set; }
    public string Action { get; set; } = "";
    public Dictionary<string, string> Fields { get; set; } = new();
    public string Get(string key)
    {
        string value = Fields?.GetValueOrDefault(key) ?? "";
        return key.EndsWith("password", StringComparison.OrdinalIgnoreCase) ? value : value.Trim();
    }
    public string Need(string key) => Get(key) is { Length: > 0 and <= 4000 } value ? value : throw new ValidationException($"Enter a valid {key}.");
}

internal record Step(string Name, string Roles, string From, string To, string Fields = "");
internal record Module(string Title, string Readers, string Writers, string Fields, string Initial = "Active", bool Editable = false, params Step[] Steps);

public sealed partial class HospitalRepository
{
    private const string Clinical = "Administrator|Medical Director|Doctor|Nurse";
    private const string Front = Clinical + "|Receptionist|Admission Officer";
    private const string Lab = Clinical + "|Laboratorist";
    private const string Pharmacy = "Administrator|Pharmacist";
    private const string Finance = "Administrator|Accountant";
    private const string Store = "Administrator|Storeman";
    private const string Blood = "Blood Bank Officer";
    private const string Imaging = "Radiologist|Radiology Technician";
    private const string Groups = "A+|A-|B+|B-|AB+|AB-|O+|O-";
    private const string Visit = "Visit:@visits";
    private const string Medicine = "Generic name,Strength,Dosage,Route,Frequency,Duration,Quantity:integer,Instructions?";
    private const string Batch = "Item:@items,Batch,Quantity:integer,Expiry:date,Unit price:amount";
    private const string Review = "Pending";
    // Field descriptors are shared by form generation and server validation.
    // @ references a local record, ? marks an optional value, | lists allowed choices.
    internal static readonly Dictionary<string, Module> Modules = new()
    {
        ["archive"] = new("Patient archive", "Administrator|Medical Records Officer", "Administrator|Medical Records Officer", "Patient:@patient,Reason", "Archived", false,
            new Step("Restore", "Administrator|Medical Records Officer", "Archived", "Restored", "Restoration reason")),
        ["visits"] = new("Visits & emergency", Front, "Administrator|Receptionist|Doctor", "Patient:@patient,Reason,Type:Normal|Emergency,Priority:Routine|Immediate|Urgent|Standard,Department:@department,Doctor?:@doctor,Nurse?:@nurse", "WAITING_TRIAGE", false,
            new("Assign", "Administrator|Receptionist|Doctor|Nurse", "*", "", "Doctor:@doctor,Nurse:@nurse,Priority:Routine|Immediate|Urgent|Standard"),
            new("Begin", "Doctor", "WAITING_CONSULTATION|LAB_COMPLETED|IMAGING_COMPLETED|UNDER_OBSERVATION", "IN_CONSULTATION"),
            new("Observe", "Doctor", "IN_CONSULTATION", "UNDER_OBSERVATION", "Observations:notes"),
            new("Disposition", "Doctor", "IN_CONSULTATION|UNDER_OBSERVATION|LAB_COMPLETED|IMAGING_COMPLETED", "DISCHARGE_PENDING", "Treatment:notes,Medication?,Follow up:notes"),
            new("Close", "Doctor", "DISCHARGE_PENDING", "", "Outcome:Discharged|Transferred|Referred,Destination?"),
            new("Cancel", "Administrator|Receptionist", "WAITING_TRIAGE", "CANCELLED", "Cancellation reason")),
        ["triage"] = new("Triage", Clinical, "Nurse", Visit + ",Chief complaint,Systolic:integer,Diastolic:integer,Heart rate:integer,Temperature C:number,SpO2:number,Respiratory rate:integer,Height cm:number,Weight kg:number,Blood sugar?:number,Clinical note?:notes,Attachment?:url", "Recorded"),
        ["diagnoses"] = new("Diagnosis categories", Clinical, "Doctor", "Diagnosis,Code?", "Active", true),
        ["consultations"] = new("Examination & history", Clinical + "|Medical Records Officer", "Doctor", Visit + ",Title,Subjective:notes,Objective:notes,Diagnosis:@diagnoses,Assessment:notes,Plan:notes", "Signed", false,
            new Step("Amend", "Doctor", "Signed", "Signed", "Amendment:notes,Reason")),
        ["care"] = new("Nursing & rounds", Clinical, "Nurse|Doctor", Visit + ",Record:Progress|Observation|Medication administration|Shift handover|Care plan|Ward receipt|Round|Procedure,Details:notes,Medication?,Dose?,Time:datetime-local", "Recorded"),
        ["templates"] = new("Lab templates", Lab, "Administrator|Laboratorist", "Category,Test,Measurements:notes", "Active", true),
        ["lab"] = new("Laboratory", Lab, "Doctor", Visit + ",Template:@templates,Clinical information:notes", "Ordered", false,
            new("Collect", "Laboratorist", "Ordered", "Collected", "Specimen ID,Sample type"),
            new("Record results", "Laboratorist", "Collected|Draft", "Draft", "Results:results,Findings:notes"),
            new("Verify", "Laboratorist", "Draft", "Verified", "Verification note"),
            new("Review", "Doctor", "Verified", "Reviewed", "Review note")),
        ["imaging"] = new("Radiology", Clinical + "|" + Imaging, "Doctor", Visit + ",Modality,Region,Indication:notes", "Ordered", false,
            new("Perform", Imaging, "Ordered", "Performed", "Study ID,Study link?:url"),
            new("Report", "Radiologist", "Performed", "Verified", "Findings:notes,Impression:notes"),
            new("Review", "Doctor", "Verified", "Reviewed", "Review note")),
        ["items"] = new("Item catalog", Store + "|Pharmacist|Laboratorist|Procurement Officer|Doctor", Store + "|Pharmacist", "Name,Category,Unit,Generic name?,Strength?", "Active", true),
        ["central"] = new("Central store", Store + "|Pharmacist|Laboratorist", Store, Batch, "Available", false, StockSteps(Store)),
        ["pharmacy"] = new("Pharmacy stock", Pharmacy + "|Doctor", Pharmacy, Batch, "Available", false, StockSteps(Pharmacy)),
        ["supplies"] = new("Lab stock", "Laboratorist|Administrator", "", "", "Available"),
        ["requests"] = new("Supply requests", Store + "|Laboratorist|Pharmacist", "Laboratorist|Pharmacist", "Central batch:@central,Quantity:integer", Review, false,
            new("Ship", Store, Review, "Shipped", "Approved quantity:integer"),
            new("Reject", Store, Review, "Rejected", "Reason"),
            new("Accept", "Laboratorist|Pharmacist", "Shipped", "Completed")),
        ["prescriptions"] = new("Prescriptions", Clinical + "|Pharmacist", "Doctor", Visit + ",Source:Internal|External,Medicine?:@pharmacy,External medicine?," + Medicine, Review, false,
            new("Dispense", "Pharmacist", Review, "Dispensed"),
            new("Cancel", "Doctor", Review, "Cancelled", "Reason")),
        ["sales"] = new("Pharmacy sales", Pharmacy + "|Accountant|Auditor", "Pharmacist", "Patient:@patient,Medicine:@pharmacy,Quantity:integer,Discount?:amount", "Sold"),
        ["movements"] = new("Stock ledger", Store + "|Pharmacist|Laboratorist|Auditor", "", "", "Posted"),
        ["issues"] = new("Medicine issues", Pharmacy + "|Accountant", "Pharmacist", "Medicine:@pharmacy,Quantity:integer,Reason", "Issued"),
        ["suppliers"] = new("Suppliers", Store + "|Procurement Officer", "Procurement Officer|Administrator", "Name,Contact,Phone,Email?:email,Address", "Active", true),
        ["purchases"] = new("Purchase orders", Store + "|Procurement Officer|Accountant", "Procurement Officer", "Supplier:@suppliers,Item:@items,Quantity:integer,Unit price:amount", Review, false,
            new("Approve", Finance, Review, "Approved"), new("Reject", Finance, Review, "Rejected", "Reason"),
            new("Receive", Store, "Approved", "Received", "Batch,Expiry:date")),
        ["services"] = new("Service catalog", Finance + "|Doctor|Receptionist", Finance, "Service,Group,Responsible role,Unit price:number", "Active", true),
        ["adjustments"] = new("Refunds & cancellations", Finance + "|Auditor", Finance, "Invoice:@invoice,Action:Refund|Cancel,Amount?:amount,Method?:Cash|Card|Bank Transfer|Insurance,Reason"),
        ["charges"] = new("Visit charges", Finance + "|Doctor|Cashier", "Doctor", Visit + ",Service:@services,Quantity:integer", "Invoiced"),
        ["categories"] = new("Expense categories", Finance + "|Pharmacist", Finance, "Category", "Active", true),
        ["expenses"] = new("Expenses", Finance + "|Pharmacist|Auditor", Finance + "|Pharmacist", "Department:Hospital|Pharmacy,Category:@categories,Amount:number,Description:notes,Date:date", "Recorded", true),
        ["wards"] = new("Bed categories", Front, "Administrator|Admission Officer", "Category,Description?", "Active", true),
        ["beds"] = new("Beds", Front, "Administrator|Admission Officer", "Ward:@wards,Bed number,Description?", "Available", false,
            new Step("Prepare", "Nurse|Admission Officer", "Cleaning", "Available")),
        ["stays"] = new("Admission requests", Front + "|Accountant", "Doctor", Visit + ",Diagnosis:notes,Instructions:notes", "Requested", false,
            new("Allocate", "Admission Officer|Administrator", "Requested", "Admitted", "Bed:@beds,Attending doctor:@doctor"),
            new("Reject", "Admission Officer|Administrator", "Requested", "Rejected", "Reason"),
            new("Prepare discharge", "Doctor", "Admitted", "Discharge pending", "Discharge summary:notes,Follow up"),
            new("Clear", Finance, "Discharge pending", "Cleared", "Clearance note"),
            new("Release", "Admission Officer|Administrator", "Cleared", "Discharged")),
        ["surgery"] = new("Operating theater", Clinical + "|Anesthesiologist|Accountant", "Doctor", Visit + ",Procedure,Room,Start:datetime-local,End:datetime-local,Chief surgeon:@doctor,Assistants?,Anesthesiologist,Surgeon fee:amount,Assistant fee:amount,Anesthesia fee:amount,Theater fee:amount,Bed fee:amount,Other fee:amount,Discount:amount,VAT percent:amount", "Scheduled", false,
            new("Preoperative check", "Doctor", "Scheduled", "Ready", "Consent reference,Assessment:notes,Checklist:notes"),
            new("Anesthesia", "Anesthesiologist", "Ready", "In theater", "Anesthesia record:notes"),
            new("Complete", "Doctor", "In theater", "Completed", "Operative note:notes,Postoperative plan:notes")),
        ["donors"] = new("Blood donors", Blood + "|Administrator", Blood, "Full name,Phone,Blood group:" + Groups + ",Screening:notes", "Active", true),
        ["blood"] = new("Blood bank", Blood + "|" + Clinical, Blood, "Donor:@donors,Unit ID,Blood group:" + Groups + ",Component,Volume ml:number,Expiry:date", "Quarantine", false,
            new("Test", Blood, "Quarantine", "Available", "Testing record:notes"), new("Discard", Blood, "Quarantine|Available", "Discarded", "Reason"),
            new("Match", Blood, "Available", "Matched", Visit + ",Compatibility test:notes"),
            new("Authorize", "Doctor", "Matched", "Authorized", "Authorization note"),
            new("Transfuse", "Nurse", "Authorized", "Transfused", "Observation:notes")),
        ["partners"] = new("Alliance hospitals", "Administrator|Employee|Doctor", "Administrator", "Hospital,Address,Contact,Phone,Email?:email", "Active", true),
        ["referrals"] = new("Clinical referrals", Clinical, "Doctor", Visit + ",Partner:@partners,Reason,Clinical notes:notes", Review, false, ReferralSteps()),
        ["dependents"] = new("Dependents", "Administrator|Employee", "Employee", "Full name,Relationship,Date of birth:date,Identity reference", Review, false,
            new("Approve", Admin, Review, "Active", "Eligibility reference"), new("Reject", Admin, Review, "Rejected", "Decision reason"),
            new("Suspend", Admin, "Active", "Suspended", "Reason")),
        ["requestsMedical"] = new("Medical requests", "Employee|Administrator", "Employee", "For:Self|Family,Dependent?:@dependents,Partner:@partners,Reason", Review, false, ReferralSteps()),
        ["claims"] = new("Insurance claims", Finance + "|Insurance Officer", "Insurance Officer", "Patient:@patient,Insurer,Policy,Eligibility reference,Amount:number", Review, false,
            new("Submit", "Insurance Officer", Review, "Submitted", "Claim reference"),
            new("Settle", Finance, "Submitted", "Paid", "Settlement reference"), new("Reject", "Insurance Officer", "Submitted", "Rejected", "Reason")),
        ["births"] = new("Birth register", Clinical + "|Medical Records Officer", "Doctor|Nurse", Visit + ",Child name,Sex:Male|Female|Other,Birth:datetime-local,Weight kg:number,Notes?:notes", "Recorded"),
        ["deaths"] = new("Death register", Clinical + "|Medical Records Officer", "Doctor", Visit + ",Death:datetime-local,Cause,Certificate number,Notes?:notes", "Recorded"),
        ["holidays"] = new("Doctor holidays", Front, "Administrator|Receptionist", "Doctor:@doctor,Date:date,Reason", "Active", true),
        ["attendance"] = new("Staff attendance", "Administrator|HR Officer", "HR Officer", "Staff:@staff,Date:date,Shift,Attendance:Present|Absent|Leave", "Recorded", true),
        ["messages"] = new("Email & SMS", "Administrator", "Administrator", "Channel:Email|SMS,Recipient,Subject?,Message:notes", "Draft", false,
            new Step("Send", "Administrator", "Draft", "Sending")),
        ["notices"] = new("Announcements", "*", "Administrator", "Title,Message:notes", "Active", true),
        ["settings"] = new("Hospital settings", "Administrator|IT Administrator", "Administrator|IT Administrator", "Hospital,Phone,Email:email,Address,Services:notes,Logo?:url,Homepage image?:url,Color?:color", "Active", true)
    };

    private static Step[] StockSteps(string role) => [
        new("Receive",role,"Available|Depleted","Available","Received quantity:integer,Receipt reference"),
        new("Reprice",role,"Available","Available","Unit price:amount"),
        new("Write off",role,"Available","Available","Removed quantity:integer,Reason"),
        new("Archive",role,"Depleted","Archived")];

    private static Step[] ReferralSteps() => [
        new("Approve",Admin,Review,"Approved","Letter reference,Letter text:notes"),
        new("Reject",Admin,Review,"Rejected","Decision reason"),
        new("Settle",Admin,"Approved","Completed","External bill number,Amount:amount,Feedback?:notes,Settlement reference")];

    private static IEnumerable<Step> Actions(Module module, string role)
    {
        if (Allowed(module.Writers, role))
        {
            yield return new("Create", module.Writers, "", module.Initial, module.Fields);
            if (module.Editable)
            {
                yield return new("Edit", module.Writers, module.Initial, module.Initial, module.Fields);
                yield return new("Archive", module.Writers, module.Initial, "Archived");
                yield return new("Restore", module.Writers, "Archived", module.Initial);
            }
        }
        foreach (var step in module.Steps)
            if (Allowed(step.Roles, role)) yield return step;
    }

    internal object Menu(UserSessionInfo u) => Modules.Where(m => Allowed(m.Value.Readers, u.Role))
        .Select(m => new { key = m.Key, title = m.Value.Title, actions = Actions(m.Value, u.Role).Select(s => new { s.Name, s.From, s.Fields }) });

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new ValidationException(message);
    }
}
