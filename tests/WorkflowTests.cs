using HospitalManagementSystem.Data;
using HospitalManagementSystem.Models;
using System.Net;
using System.Net.Http.Json;

namespace HospitalManagementSystem.Tests;

internal static class WorkflowTests
{
    public static async Task Run(HospitalRepository repo, HttpClient client, Action<string, Func<bool>> check)
    {
        var admin = repo.Authenticate("admin", "Admin@123").User!;
        string password = Guid.NewGuid().ToString("N");
        Command Input(string fields, string action = "Create", Entry? row = null) => new()
        {
            Action = action,
            Id = row?.Id ?? 0,
            Version = row?.Version ?? 0,
            Fields = fields.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1])
        };
        UserSessionInfo Staff(string role, string name)
        {
            repo.Account(Input($"Role={role};Username={name};Full name={name};Email={name}@example.test;Phone=12345678;Password={password};Doctor=1"), admin);
            return repo.Authenticate(name, password).User!;
        }
        var nurse = Staff("Nurse", "nurse");
        var doctor = Staff("Doctor", "doctor");
        var lab = Staff("Laboratorist", "lab");
        var supervisor = Staff("Laboratory Supervisor", "supervisor");
        var pharmacy = Staff("Pharmacist", "pharmacy");
        var store = Staff("Storeman", "store");
        Entry Get(string kind, int id) => repo.Records(kind, admin).Single(r => r.Id == id);
        Entry Create(UserSessionInfo actor, string kind, string fields) => Get(kind, repo.Execute(kind, Input(fields), actor));
        Entry Act(UserSessionInfo actor, Entry row, string action, string fields = "") => Get(row.Kind, repo.Execute(row.Kind, Input(fields, action, row), actor));
        void Denied<T>(string name, Action attempt) where T : Exception
        {
            check(name, () => { try { attempt(); return false; } catch (T) { return true; } });
        }
        foreach (var u in new[] { admin, nurse, doctor, lab, supervisor, pharmacy, store }) repo.Options(u);
        var login = await client.PostAsJsonAsync("/api/auth/login", new { username = "nurse", password });
        var noFinance = await client.GetAsync("/api/billing");
        var noStaff = await client.GetAsync("/api/work/staff");
        var noOrders = await client.PostAsJsonAsync("/api/work/lab", Input(""));
        check("Nurse cannot access finance, staff or order tests", () => login.IsSuccessStatusCode && new[] { noFinance, noStaff, noOrders }.All(r => r.StatusCode == HttpStatusCode.Forbidden));
        repo.Account(new Command { Action = "Deactivate", Id = nurse.UserId }, admin);
        var revoked = await client.GetAsync("/api/auth/me");
        check("Account deactivation revokes active sessions", () => revoked.StatusCode == HttpStatusCode.Unauthorized);
        repo.Account(new Command { Action = "Activate", Id = nurse.UserId }, admin);

        string arrival = "Patient=10;Department=1;Reason=Test;Type=Emergency;Priority=Urgent";
        var visit = Create(admin, "visits", arrival);
        int vid = visit.Id;
        Entry Current() => Get("visits", vid);
        Denied<ValidationException>("Duplicate open visit refused", () => Create(admin, "visits", arrival));
        string vitals = $"Visit={vid};Chief complaint=Test;Systolic=120;Diastolic=80;Heart rate=77;Temperature C=36;SpO2=98;Respiratory rate=17;Height cm=180;Weight kg=81";
        Denied<UnauthorizedAccessException>("Admin cannot sign triage", () => Create(admin, "triage", vitals));
        var triage = Create(nurse, "triage", vitals);
        check("Triage calculates BMI and queues consultation", () => triage.Num("BMI") == 25 && Current().Status == "WAITING_CONSULTATION");
        Denied<ValidationException>("Repeat triage refused", () => Create(nurse, "triage", vitals));
        Act(doctor, Current(), "Begin");
        var diagnosis = Create(doctor, "diagnoses", "Diagnosis=Example");
        Create(doctor, "consultations", $"Visit={vid};Title=Assessment;Subjective=Test;Objective=Test;Diagnosis={diagnosis.Id};Assessment=Test;Plan=Test");
        var template = Create(lab, "templates", "Test=Panel;Category=Test;Measurements=Reading");
        Entry Order() => Create(doctor, "lab", $"Visit={vid};Template={template.Id};Clinical information=Test");
        var order = Order();
        var other = Order();
        Entry Draft(Entry req) => Act(lab, Act(lab, req, "Collect", "Sample type=Example;Specimen ID=S" + req.Id), "Record results", "Results={\"Reading\":\"4\"};Findings=Test");
        Entry Verify(Entry req) => Act(supervisor, req, "Verify", "Verification note=Checked");
        var draft = Draft(order);
        check("Draft lab results hidden from clinicians", () => repo.Records("lab", doctor).Single(r => r.Id == draft.Id).Get("Results") == "");
        Denied<ValidationException>("Lab cannot verify own result", () => Act(lab, draft, "Verify", "Verification note=Test"));
        var final = Verify(draft);
        check("Open second lab request prevents early completion", () => Current().Status == "PENDING_LAB");
        var final2 = Verify(Draft(other));
        check("All verified reports return patient to doctor", () => Current().Status == "LAB_COMPLETED");
        foreach (var result in new[] { final, final2 }) Act(doctor, result, "Review", "Review note=Reviewed");

        var item = Create(store, "items", "Name=Test;Category=Medication;Unit=Box");
        string batch = $"Item={item.Id};Quantity=20;Batch=X;Expiry=2099-10-10;Unit price=12.50";
        Denied<ValidationException>("Expired stock rejected", () => Create(store, "central", batch.Replace("2099", "2000")));
        var stock = Create(store, "central", batch);
        var request = Create(pharmacy, "requests", $"Central batch={stock.Id};Quantity=8");
        var shipment = Act(store, request, "Ship", "Approved quantity=6");
        Denied<UnauthorizedAccessException>("Store cannot accept its own shipment", () => Act(store, shipment, "Accept"));
        Act(pharmacy, shipment, "Accept");
        Denied<ConflictException>("Shipment cannot be accepted twice", () => Act(pharmacy, shipment, "Accept"));
        var medicine = repo.Records("pharmacy", pharmacy).Single();
        check("Stock transferred exactly once", () => Get("central", stock.Id).Int("Quantity") == 14 && medicine.Int("Quantity") == 6);
        var rx = Create(doctor, "prescriptions", $"Visit={vid};Source=Internal;Medicine={medicine.Id};Generic name=Example;Strength=Example;Dosage=Example;Route=Example;Frequency=Example;Duration=Example;Quantity=2");
        var dispensed = Act(pharmacy, rx, "Dispense");
        Denied<ConflictException>("Double dispensing blocked", () => Act(pharmacy, rx, "Dispense"));
        Denied<ValidationException>("Excess discount rolls back sale", () => Create(pharmacy, "sales", $"Patient=10;Medicine={medicine.Id};Quantity=2;Discount=99"));
        check("Dispensing posts invoice without closing visit", () => Get("pharmacy", medicine.Id).Int("Quantity") == 4 && repo.GetBill(dispensed.Bill!.Value)!.OutstandingBalance == 25 && Current().Status == "IN_CONSULTATION");
        var ward = Create(admin, "wards", "Category=Test");
        var bed = Create(admin, "beds", $"Ward={ward.Id};Bed number=B1");
        var stay = Create(doctor, "stays", $"Visit={vid};Diagnosis=Test;Instructions=Test");
        var admitted = Act(admin, stay, "Allocate", $"Bed={bed.Id};Attending doctor=1");
        check("Bed allocation links inpatient admission", () => repo.GetAdmission(admitted.Admission!.Value)!.PatientId == 10 && Get("beds", bed.Id).Status == "Occupied");
        var discharge = Act(doctor, admitted, "Prepare discharge", "Discharge summary=Test;Follow up=Test");
        Denied<ValidationException>("Unpaid visit prevents inpatient clearance", () => Act(admin, discharge, "Clear", "Clearance note=Checked"));
        repo.RecordPayment(dispensed.Bill!.Value, new PaymentInput { Amount = 25, PaymentMethod = "Cash" }, "test");
        Act(admin, Act(admin, discharge, "Clear", "Clearance note=Checked"), "Release");
        check("Release closes admission and visit and flags cleaning", () => Current().Status == "DISCHARGED" && Get("beds", bed.Id).Status == "Cleaning" && repo.GetAdmission(admitted.Admission!.Value)!.Status == "Discharged");
        check("Patient can return for another visit", () => Create(admin, "visits", arrival).Id != vid);
        var returning = repo.Records("visits", admin).First();
        var second = Create(admin, "visits", arrival.Replace("Patient=10", "Patient=9"));
        Create(nurse, "triage", vitals.Replace("Visit=" + vid + ";", "Visit=" + second.Id + ";"));
        Create(nurse, "triage", vitals.Replace("Visit=" + vid + ";", "Visit=" + returning.Id + ";"));
        var firstRequest = Create(doctor, "stays", $"Visit={returning.Id};Diagnosis=Test;Instructions=Test");
        var competing = Create(doctor, "stays", $"Visit={second.Id};Diagnosis=Test;Instructions=Test");
        Act(nurse, Get("beds", bed.Id), "Prepare");
        Act(admin, firstRequest, "Allocate", $"Bed={bed.Id};Attending doctor=1");
        Denied<ValidationException>("Occupied bed cannot be assigned twice", () => Act(admin, competing, "Allocate", $"Bed={bed.Id};Attending doctor=1"));
        var cart = Input("Patient=10");
        cart.Items = [Input($"Patient=10;Medicine={medicine.Id};Quantity=2").Fields, Input($"Patient=10;Medicine={medicine.Id};Quantity=3").Fields];
        Denied<ValidationException>("Cart exceeding stock fails", () => repo.Execute("sales", cart, pharmacy));
        check("Failed cart rolls back earlier lines", () => Get("pharmacy", medicine.Id).Int("Quantity") == 4 && repo.Records("sales", admin).Count == 0);
        cart.Items[1]["Quantity"] = "1";
        repo.Execute("sales", cart, pharmacy);
        check("Successful cart posts both lines", () => Get("pharmacy", medicine.Id).Int("Quantity") == 1 && repo.Records("sales", admin).Count == 2);
        var invoice = repo.Records("sales", admin).First().Bill!.Value;
        repo.RecordPayment(invoice, new PaymentInput { Amount = 10, PaymentMethod = "Cash" }, "test");
        Denied<ValidationException>("Cannot refund more than collected", () => Create(admin, "adjustments", $"Invoice={invoice};Action=Refund;Amount=12;Method=Cash;Reason=Test"));
        Create(admin, "adjustments", $"Invoice={invoice};Action=Refund;Amount=10;Method=Cash;Reason=Test");
        check("Refund balances payment history", () => repo.GetBill(invoice)!.AmountPaid == 0 && repo.ListPaymentTransactions(invoice).Sum(t => t.Amount) == 0);
        Create(admin, "adjustments", $"Invoice={invoice};Action=Cancel;Reason=Test");
        check("Cancelled charge retained with no debt", () => repo.GetBill(invoice)!.Status == "Cancelled" && repo.GetBill(invoice)!.OutstandingBalance == 0);
        Denied<ConflictException>("Cancelled charge cannot be paid", () => repo.RecordPayment(invoice, new PaymentInput { Amount = 1, PaymentMethod = "Cash" }, "test"));
        var holiday = Create(admin, "holidays", "Doctor=1;Date=2030-01-01;Reason=Test");
        check("Holiday removes available slots", () => repo.Availability(1, "2030-01-01").Count == 0);
        Act(admin, holiday, "Archive");
        check("Working hours generate available slots", () => repo.Availability(1, "2030-01-01").Contains("09:00"));
        var account = Input($"Full name=Employee;Username=employee;Email=employee@example.test;Employee ID=123;Phone=111;Password={password};Confirm password={password}");
        repo.AddUser(account, "Employee", true);
        check("Pending employee cannot sign in", () => !repo.Authenticate("employee", password).Success);
        var db = new SqliteDb(repo.DatabasePath);
        var approval = Input("Patient=10", "Activate");
        approval.Id = db.ExecuteScalar<int>("SELECT user_id FROM users WHERE username='employee'");
        repo.Account(approval, admin);
        var employee = repo.Authenticate("employee", password).User!;
        var partner = Create(admin, "partners", "Hospital=Partner;Address=Town;Contact=Office;Phone=123");
        var referral = Create(employee, "requestsMedical", $"Partner={partner.Id};For=Self;Reason=Test");
        check("Approved account linked to its patient", () => referral.Patient == 10);
        Denied<UnauthorizedAccessException>("Employee cannot approve own letter", () => Act(employee, referral, "Approve"));
        var approved = Act(admin, referral, "Approve", "Letter reference=ABC;Letter text=Approved");
        Act(admin, approved, "Settle", "External bill number=123;Amount=80;Settlement reference=ABC");
        check("Employee sees settled request", () => repo.Records("requestsMedical", employee).Single().Status == "Completed");
        Denied<UnauthorizedAccessException>("Employee cannot access patient directory history", () => repo.History(9, employee));
        Denied<InvalidOperationException>("Audit entries cannot be modified", () => db.ExecuteNonQuery("UPDATE activity SET event='changed' WHERE id=1"));
        var radiologist = Staff("Radiologist", "imaging");
        var study = Create(doctor, "imaging", $"Visit={second.Id};Modality=Test;Region=Test;Indication=Test");
        Act(radiologist, Act(radiologist, study, "Perform", "Study ID=1"), "Report", "Findings=Test;Impression=Test");
        check("Imaging preserves pending admission", () => Get("visits", second.Id).Status == "ADMISSION_REQUESTED" && Get("imaging", study.Id).Status == "Verified");
        Act(admin, competing, "Reject", "Reason=Test");
        check("Imaging returns to clinical queue", () => Get("visits", second.Id).Status == "IMAGING_COMPLETED");
        var bloodOfficer = Staff("Blood Bank Officer", "bloodbank");
        var donor = Create(bloodOfficer, "donors", "Full name=Donor;Phone=123;Blood group=A+;Screening=Example");
        var unit = Create(bloodOfficer, "blood", $"Donor={donor.Id};Unit ID=TEST;Blood group=A+;Component=Example;Volume ml=10;Expiry=2099-01-01");
        var tested = Act(bloodOfficer, unit, "Test", "Testing record=Example");
        var match = Act(bloodOfficer, tested, "Match", $"Visit={second.Id};Compatibility test=Example");
        var authorized = Act(doctor, match, "Authorize", "Authorization note=Example");
        Act(nurse, authorized, "Transfuse", "Observation=Example");
        check("Blood unit traceability", () => Get("blood", unit.Id).Status == "Transfused" && Get("blood", unit.Id).Patient == 9);
        var anesthetist = Staff("Anesthesiologist", "anesthesia");
        string operation = $"Visit={second.Id};Procedure=Example;Room=Test;Start=2030-01-01T12:00;End=2030-01-01T13:00;Chief surgeon=1;Anesthesiologist=Example;Surgeon fee=50;Assistant fee=20;Anesthesia fee=10;Theater fee=20;Bed fee=10;Other fee=0;Discount=10;VAT percent=15";
        var surgery = Create(doctor, "surgery", operation);
        Denied<ValidationException>("Surgery prevents overlapping bookings", () => Create(doctor, "surgery", operation));
        var ready = Act(doctor, surgery, "Preoperative check", "Consent reference=Example;Assessment=Example;Checklist=Example");
        var operating = Act(anesthetist, ready, "Anesthesia", "Anesthesia record=Example");
        var completed = Act(doctor, operating, "Complete", "Operative note=Test;Postoperative plan=Test");
        check("Procedure fees, discount and VAT reach billing", () => repo.GetBill(completed.Bill!.Value)!.ServiceCharges == 115);
        var procurement = Staff("Procurement Officer", "procure");
        var supplier = Create(procurement, "suppliers", "Name=Vendor;Contact=Example;Phone=123;Address=Test");
        var purchase = Create(procurement, "purchases", $"Supplier={supplier.Id};Item={item.Id};Quantity=10;Unit price=10");
        Act(store, Act(admin, purchase, "Approve"), "Receive", "Batch=Order;Expiry=2099-01-01");
        var receipt = repo.Records("central", admin).First();
        check("Procurement posts delivery to stock", () => receipt.Get("Batch") == "Order" && receipt.Int("Quantity") == 10);
        var supply = Create(lab, "requests", $"Central batch={receipt.Id};Quantity=3");
        var sent = Act(store, supply, "Ship", "Approved quantity=3");
        Denied<UnauthorizedAccessException>("Pharmacy cannot accept laboratory delivery", () => Act(pharmacy, sent, "Accept"));
        Act(lab, sent, "Accept");
        check("Lab accepts departmental supplies", () => repo.Records("supplies", lab).First().Int("Quantity") == 3);
        var service = Create(admin, "services", "Service=Test;Group=Consultation;Responsible role=Doctor;Unit price=25");
        var charge = Create(doctor, "charges", $"Visit={second.Id};Service={service.Id};Quantity=3");
        check("Catalog charge uses server price", () => repo.GetBill(charge.Bill!.Value)!.ServiceCharges == 75);
        var clinicalReferral = Create(doctor, "referrals", $"Visit={second.Id};Partner={partner.Id};Reason=Example;Clinical notes=Example");
        Act(admin, clinicalReferral, "Approve", "Letter reference=Test;Letter text=Test");
        Denied<UnauthorizedAccessException>("Referral attachments restricted to administration", () => repo.Attach(doctor, clinicalReferral.Id, []));
        Denied<ValidationException>("Invalid referral file rejected", () => repo.Attach(admin, clinicalReferral.Id, [1, 2, 3]));
        var category = Create(admin, "categories", "Category=Travel");
        var expense = Create(admin, "expenses", $"Department=Hospital;Category={category.Id};Amount=10;Description=Test;Date=2030-01-01");
        Denied<UnauthorizedAccessException>("Pharmacy cannot edit unrelated expenses", () => Act(pharmacy, expense, "Archive"));
        var insurer = Staff("Insurance Officer", "insurer");
        var claim = Create(insurer, "claims", "Patient=9;Insurer=Example;Policy=Example;Eligibility reference=ABC;Amount=15");
        var submitted = Act(insurer, claim, "Submit", "Claim reference=ABC");
        check("Insurance settlement recorded", () => Act(admin, submitted, "Settle", "Settlement reference=Test").Status == "Paid");
        var dependent = Create(employee, "dependents", "Full name=Family;Relationship=Child;Date of birth=2014-01-01;Identity reference=XYZ");
        var family = $"Partner={partner.Id};For=Family;Dependent={dependent.Id};Reason=Test";
        Denied<ValidationException>("Dependent eligibility required", () => Create(employee, "requestsMedical", family));
        Act(admin, dependent, "Approve", "Eligibility reference=Example");
        check("Eligible dependent request saved", () => Create(employee, "requestsMedical", family).Owner == employee.UserId);
        var otherEmployee = employee with { UserId = pharmacy.UserId };
        Denied<UnauthorizedAccessException>("Cannot use another employee's dependent", () => Create(otherEmployee, "requestsMedical", family));
        check("Employee records are private", () => repo.Records("requestsMedical", otherEmployee).Count == 0);
        var testPatient = repo.CreatePatient(new PatientInput { FullName = "Archive Example", DateOfBirth = "2000-01-01", Phone = "555-7777", Address = "Address", EmergencyContact = "Example 555-8888", Gender = "Other", Allergies = "Recorded" });
        var archive = Create(admin, "archive", $"Patient={testPatient.PatientId};Reason=Duplicate");
        check("Archiving hides directory record and retains history", () => repo.ListPatients("Archive Example").Count == 0 && repo.GetPatient(testPatient.PatientId)!.Allergies == "Recorded");
        Act(admin, archive, "Restore", "Restoration reason=Reviewed");
        check("Archived patient can be restored", () => repo.ListPatients("Archive Example").Count == 1);
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HMS_SMS_URL")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HMS_SMS_TOKEN")))
        {
            var message = Create(admin, "messages", "Channel=SMS;Recipient=+10000000000;Message=Example");
            await repo.Dispatch(Input("", "Send", message), admin, 0);
            check("Unconfigured gateway never claims success", () => Get("messages", message.Id).Status == "Not configured");
        }
        var newRepo = new HospitalRepository(repo.DatabasePath);
        check("Reopening database preserves visits and migrations", () => newRepo.Records("visits", admin).Count == 3);
        foreach (var role in HospitalRepository.Roles)
        {
            var actor = admin with { Role = role };
            check(role + " reference lists", () => repo.Options(actor) != null);
        }
        var super = admin with { Role = HospitalRepository.Super };
        var hospital = Input($"Name=Branch;Email=branch@example.test;Phone=111;Address=Test;Username=branch;Password={password};Full name=Branch");
        Denied<UnauthorizedAccessException>("Local admin cannot manage network", () => repo.Hospital(hospital, admin));
        repo.Hospital(hospital, super);
        var branch = repo.Branch(1);
        check("Branch has no sample records or demo login", () => !branch.Authenticate("admin", "Admin@123").Success && branch.Authenticate("branch", password).Success && branch.ListPatients().Count == 0);
        repo.Hospital(new Command { Id = 1, Action = "Stop" }, super);
        Denied<UnauthorizedAccessException>("Stopped branch blocked", () => repo.Branch(1));
    }
}
