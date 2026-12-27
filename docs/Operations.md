# Hospital operations guide

The application remains a local educational prototype for fictional data. Run it from the project directory with .NET 10 and SQLite with JSON support. The older diagrams and SQL Server sample show the original teaching project. The running application uses SQLite and the embedded migrations in `database/migrations`.

## Quick start

Use a fresh demonstration database to keep the bundled database unchanged.

```bash
dotnet run -- --db "$(mktemp -d)/demo.db" --no-browser
```

Open the loopback URL printed by the program. A fresh sample database uses three built-in demo shortcuts. The classroom database named `hms-demo.db` displays nine fixed role shortcuts on the main hospital sign-in page. They select usernames only. Enter the individual password separately. These shortcuts do not provision users or change permissions. **Staff & employee approvals** lets the administrator create accounts with individual passwords. A Doctor or Surgeon needs a physician selected from Doctors. A Patient needs a patient selected from Patients. New branches start empty. Set up departments, doctors and patients there first.

To provision the optional network administrator, supply a private password of at least 12 characters on first startup. Use a persistent, private directory for the demo network.

```bash
demo_dir=$(mktemp -d)
read -rsp 'Network password: ' HMS_NETWORK_PASSWORD
echo
HMS_NETWORK_PASSWORD="$HMS_NETWORK_PASSWORD" dotnet run -- --db "$demo_dir/main.db" --no-browser
unset HMS_NETWORK_PASSWORD
```

Sign in as `network` and open **Hospital network**. Create a branch and its first administrator. Sign out, select the branch and sign back in to work there. Network users can select another branch with the same network credentials. Only the network account can manage hospital administrators and branch access. Changing the environment variable later does not reset the password. Staff must use individual credentials. No shared default staff password is created.

Each branch uses a separate SQLite database beside the main file. The session selects the database on the server. Never copy an individual file over a working network. The main demo still has public sample credentials. Keep the server on loopback.

## Walkthrough

1. **Reception** finds or registers a patient, opens the profile and starts a visit. Normal and emergency visits share a queue. Emergency priority controls sorting. Use Calendar in Appointments to select a date and schedule or edit bookings. The roster parser recognizes ranges such as `Mon-Fri 08:30-16:30`. Other free-text schedules allow all hours, subject to holidays and existing reservations. Suggestions are spaced 30 minutes apart.
2. **Nurse** opens Triage and chooses a waiting visit. Saving measurements calculates BMI and queues the patient for consultation. Nursing & rounds records observations, handovers, care plans and procedures.
3. **Doctor** creates diagnosis categories, then opens Visits & emergency → View. The visit links to consultation, tests, prescriptions, service charges, referrals and admission requests. The patient profile includes prior visits. Corrections to signed notes use Amend. The visit queue is hospital-wide within authorized roles. Assignments are routing information.
4. **Laboratorist** creates a template with one unique measurement per line, including the unit and reference interval. A doctor orders the template. Lab staff collect a specimen, enter results and save a draft. A second lab professional verifies it. The doctor reviews each completed report. Imaging has separate performance, reporting and review steps. No physical devices are connected.
5. **Storeman** creates catalog items and central batches. Pharmacy or lab submits a request. The store ships an approved quantity or rejects it. The receiving department accepts the delivery. Procurement staff can use suppliers and purchase orders. Receive, write-off, dispatch and issue actions record stock changes.
6. **Pharmacist** dispenses a pending internal prescription or records a direct sale for a registered patient. External prescriptions consume no stock. For multiple medicines or charges, use Add another item for each preceding line, then Save the final line. A transaction posts the whole group or rolls it back. Each billable line gets an invoice. Sales and dispensing record charges, while the cashier collects payments separately.
7. **Accountant** manages service prices, invoices, expenses and adjustments. The cashier can record payments and print receipts from History. Refunds appear as negative ledger entries. Cancel an unpaid invoice through Refunds & cancellations. Cancellation does not reverse a physical stock movement.
8. **Inpatient care** starts with the doctor's admission request. Create a bed category and bed before allocating. The admission officer allocates the bed. The doctor prepares discharge, finance checks the linked balances and clears the stay, and the admission officer releases the bed. A nurse or admission officer prepares it for reuse. Use this route for a tracked bed. The original Admissions page remains available for legacy ward records.
9. **Specialized departments** cover theater scheduling, assessment and procedure documentation, donor registration, component identification, testing, matching, authorization, transfusion, birth and death records, claims, and staff attendance. These are documentation workflows. They do not determine clinical safety or eligibility.
10. **Employees** register from the sign-in page. The administrator verifies identity and links the correct patient before activation. Register and approve a dependent before requesting family support. An active alliance hospital is required. Administrators approve or reject requests, attach administrative PDFs up to 2 MiB and record settlements. Approved letters are printable. Patients and employees can book appointments and view their own results, invoices and payments.
11. **Reporting** uses the existing dashboard and Reports alongside the module filters. Consultations group diagnoses by age and sex. CSV and Print / PDF use the current selection. Excel exports the authorized module, including rows outside the current filter. PDF creation uses the browser print dialog. Navigation labels support English, Amharic and Afaan Oromo. Forms and clinical content remain English.

## Integrations

The optional gateway adapters use HTTPS POST and a bearer token, with redirects disabled. Credentials belong in the server environment. No gateway is configured by default. A compatible intermediary is required if a provider uses a different protocol.

| Variables | JSON request | JSON response |
|---|---|---|
| HMS_ERP_URL and HMS_ERP_TOKEN | hospital, employeeId, email | matched boolean, optional fullName |
| HMS_EMAIL_URL and HMS_EMAIL_TOKEN | hospital, recipient, subject, body, id | accepted boolean |
| HMS_SMS_URL and HMS_SMS_TOKEN | hospital, recipient, subject, body, id | accepted boolean |

ERP matches still require local approval because employee numbers and email addresses alone do not demonstrate identity. If ERP is absent, applications go to manual review. When a configured ERP fails, registration stops. Email & SMS saves drafts and requires a separate Send action. Accepted means the gateway accepted a submission. It does not establish delivery. Investigate unknown outcomes with the provider before sending again. Administrative PDFs are stored as data and downloaded as attachments. The app checks the size and PDF header only. Files are not scanned for malware.

## Backups and verification

Stop the server before backing up to keep the files synchronized. The CLI uses GnuPG on the local machine, prompts for a passphrase, and keeps temporary plaintext snapshots in a temporary directory during the operation. Choose a private environment with sufficient storage. Restore to a new path.

```bash
dotnet run -- --db "$demo_dir/main.db" --backup "$demo_dir/network.zip.gpg"
dotnet run -- --db "$demo_dir/restored.db" --restore "$demo_dir/network.zip.gpg"
dotnet run -- --db "$demo_dir/restored.db" --no-browser
```

The backup includes inactive branches. Restoration verifies SQLite integrity, foreign keys and expected tables. Branch files keep their identifiers under the new root filename. Existing database files are never overwritten. Backups are encrypted. The active SQLite databases are not encrypted by this application.

## Maintenance

- Run `dotnet build -c Release` and `dotnet run -c Release --no-build -- --test`. Tests create temporary databases. The project has a custom test runner.
- New module actions and role lists live in `Data/Workflows.cs`. The API uses those definitions for validation and the UI uses them for forms. Domain logic lives in the clinical, stock, finance, communication and access files. The original CRUD endpoints remain in `Web/HospitalWebServer.cs`.
- New records reference patients, visits, authors, bills and admissions through foreign keys. Module-specific fields are validated by the application and stored in JSON. Cross-module selectors use server-validated local IDs. The activity table retains change snapshots for workflow operations. Original CRUD endpoints log write requests and may include rejected attempts. The audit UI displays the latest 1,000 events. A database owner could still modify the schema.
- Startup applies numbered migrations in a transaction. The unique appointment index requires pre-existing scheduled slots to be distinct. If inconsistent legacy data prevents migration, preserve the original and reconcile the conflicting slots on a copy.
- Before any real use, replace demo authentication and review clinical authorization, identity verification, privacy, audit coverage, backup handling, provider contracts, concurrency, load and clinical workflows. The prototype has no production deployment, clinical accreditation, live device feed, payroll engine or verified external settlement system.
