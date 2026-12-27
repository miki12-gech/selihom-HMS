"use strict";

function createWorkspace({
  state,
  VIEW_META,
  $,
  esc,
  api,
  openModal,
  closeModal,
  showToast,
  navigateTo,
  submitModalForm,
  statusBadge,
  openPatientDetailsModal,
  todayIso,
  loadAndRenderCurrentView,
}) {
  let menu,
    modules = new Map(),
    personal,
    selection = {};
  const endpoint = (key) => "/api/work/" + key;
  const get = (key) => api(endpoint(key));
  const run =
    (fn) =>
    (...args) =>
      Promise.resolve()
        .then(() => fn(...args))
        .catch((e) => showToast(e.message, "error"));
  const custom = (key) => modules.has(key);
  const allowed = (key) => custom(key) || menu.views.includes(key);
  const home = () => (menu.views.includes("dashboard") ? "dashboard" : "overview");
  const closed = ["DISCHARGED", "TRANSFERRED", "REFERRED", "CANCELLED"];
  const action = (name, fields = "", from = "") => ({ name, fields, from });
  const staffFields = "Full name,Username,Password:password,Phone,Email:email";
  const branchFields = "Name,Email:email,Phone,Address";
  const button = (label, attr) =>
    `<button type="button" class="btn btn-secondary btn-sm" ${attr}>${esc(label)}</button>`;
  const pairs = (values) =>
    `<div class="detail-kv-grid">${Object.entries(values)
      .filter(([, v]) => v !== "" && v != null)
      .map(
        ([k, v]) =>
          `<div><div class="detail-kv-label">${esc(k)}</div><div class="detail-kv-val">${esc(v)}</div></div>`,
      )
      .join("")}</div>`;
  const groups = {
    "Clinical care": "visits triage consultations diagnoses care lab templates imaging prescriptions",
    "Inpatient & surgery": "stays wards beds surgery donors blood births deaths",
    "Stock & pharmacy": "pharmacy sales issues items central requests supplies movements purchases suppliers",
    "Finance & referrals":
      "services charges adjustments expenses categories claims referrals dependents requestsMedical partners",
    Administration: "hospitals staff archive holidays attendance settings messages audit",
    "My account": "personal notices profile",
  };
  const create = (key) => modules.get(key)?.actions.find((a) => a.name === "Create");
  async function configure(user) {
    menu = await get("menu");
    $("hospital").value = String(menu.hospital);
    selection = {};
    personal = null;
    modules = new Map(menu.modules.map((m) => [m.key, m]));
    const add = (key, title, actions = []) => modules.set(key, { title, key, actions });
    if (!menu.views.includes("dashboard")) add("overview", "Dashboard");
    if (["Cashier", "Accountant"].includes(menu.role)) menu.views = menu.views.filter((key) => key !== "patients");
    if (menu.role === "Administrator") {
      add("staff", "Staff & employee approvals", [
        action(
          "Create",
          staffFields +
            ",Role:" +
            menu.roles.join("|") +
            ",Department?:@department,Doctor?:@doctor,Patient?:@patient",
        ),
      ]);
    }
    if (user.role === "Super Administrator")
      add("hospitals", "Hospital network", [
        action("Create", branchFields + ",Full name,Username,Password:password"),
      ]);
    if (["Administrator", "Auditor"].includes(menu.role)) add("audit", "Activity history");
    if (["Employee", "Patient"].includes(user.role))
      add("personal", "My appointments & results", [action("Create", "Doctor:@doctor,Date:date,Time:time,Reason")]);
    add("profile", "My profile", [
      action("Profile", "Full name,Phone?,Email?:email,Current password:password,Password?:password"),
    ]);
    const nav = document.querySelector(".sidebar-nav");
    nav.querySelectorAll(".work-nav").forEach((n) => n.remove());
    nav
      .querySelectorAll(".nav-item")
      .forEach((n) => n.classList.toggle("hidden", !menu.views.includes(n.dataset.view)));
    const link = (key) => {
      const m = modules.get(key),
        next = create(key) || (key === "profile" && m.actions[0]);
      VIEW_META[key] = {
        title: m.title,
        subtitle:
          user.role +
          " · " +
          (menu.info.settings?.Hospital || $("hospital").selectedOptions[0]?.textContent || "Hospital"),
        actionLabel: next
          ? key === "profile"
            ? "Edit profile"
            : key === "personal"
              ? "+ Book appointment"
              : key === "visits"
                ? "+ Start visit"
                : "+ New record"
          : "Refresh",
        action: run(() => (next ? form(key, next) : loadAndRenderCurrentView())),
      };
      return `<button class="nav-item" data-view="${key}"><span class="nav-icon">◇</span><span>${esc(m.title)}</span></button>`;
    };
    if (custom("overview"))
      nav.insertAdjacentHTML("afterbegin", link("overview").replace("nav-item", "nav-item work-nav"));
    for (const [title, keys] of Object.entries(groups)) {
      const available = keys.split(" ").filter(custom);
      if (available.length)
        nav.insertAdjacentHTML(
          "beforeend",
          `<div class="work-nav"><div class="section-name">${title}</div>${available.map(link).join("")}</div>`,
        );
    }
    nav.querySelectorAll(".work-nav[data-view],.work-nav [data-view]").forEach(
      (n) =>
        (n.onclick = () => {
          $("sidebar").classList.remove("open");
          navigateTo(n.dataset.view);
        }),
    );
    $("navLanguage").value = localStorage.getItem("hmsNav") || "en";
    $("navLanguage").onchange = hospitalNavigation.translate;
    hospitalNavigation.translate();
    document.querySelector(".sidebar-brand").textContent =
      menu.info.settings?.Hospital ||
      ($("hospital").value === "0" ? "Selihom HMS" : $("hospital").selectedOptions[0].textContent);
    document.documentElement.style.setProperty("--primary", menu.info.settings?.Color || "#0f766e");
    if (!allowed(state.view)) state.view = home();
  }

  async function deepLink() {
    const { path, patient } = hospitalNavigation;
    if (!path || location.hash || location.search || !allowed(hospitalNavigation.key)) return;
    if (patient && !["Cashier", "Accountant"].includes(menu.role)) {
      const id = Number(patient[2]);
      if (patient[1] === "patients/edit" && menu.write.includes("patients"))
        return document.querySelector(`[data-act="edit"][data-id="${id}"]`)?.click();
      return openPatientDetailsModal(id);
    }
    if (path === "calendar") return calendar();
    if (path === "emergency" && $("emergencies")) {
      $("emergencies").checked = true;
      $("emergencies").dispatchEvent(new Event("change"));
    }
    if (path === "patients/new" && menu.write.includes("patients")) $("addPatientBtn")?.click();
    if (["triage/new", "lab/template/add", "referral/new"].includes(path) && create(state.view))
      return form(state.view, create(state.view));
    if (["email", "sms"].includes(path) && create("messages"))
      return form("messages", create("messages"), {}, { Channel: path === "sms" ? "SMS" : "Email" });
  }

  function permissions(view) {
    const readonly = !custom(view) && !menu.write.includes(view) && !["reports", "dashboard"].includes(view);
    const cashier = menu.role === "Cashier" && view === "billing";
    $("mainContent").classList.toggle("view-only", readonly);
    $("mainContent").classList.toggle("cashier", cashier);
    $("topbarPrimaryBtn").classList.toggle(
      "hidden",
      readonly || cashier || (view === "dashboard" && !menu.write.includes("patients")),
    );
  }

  async function publicPortal() {
    const refresh = async () => {
      const id = $("hospital").value;
      const { hospitals, info, classroomDemo } = await api("/api/public?hospital=" + id);
      if ($("hospital").value !== id) return;
      $("sampleAccounts").classList.toggle("hidden", !!classroomDemo);
      $("classroomAccounts").classList.toggle("hidden", !classroomDemo);
      document.querySelector(".demo-title").textContent = classroomDemo
        ? "Demo staff · Select a role, then enter your password"
        : "Demo Staff Accounts (Click to Fill)";
      $("hospital").innerHTML =
        '<option value="0">Selihom General Hospital</option>' +
        hospitals.map((h) => `<option value="${h.id}">${esc(h.name)}</option>`).join("");
      $("hospital").value = id;
      $("hospitalPicker").classList.toggle("hidden", !hospitals.length);
      document.querySelector(".demo-credentials-box").classList.toggle("hidden", id !== "0");
      const h = hospitals.find((h) => h.id === Number(id));
      document.querySelector(".brand-badge h1").textContent =
        info.settings?.Hospital || h?.name || "Selihom General Hospital";
      const logo = document.querySelector(".brand-badge img");
      logo?.remove();
      if (info.settings?.Logo) {
        const image = new Image(48, 48);
        image.alt = "";
        image.referrerPolicy = "no-referrer";
        image.src = info.settings.Logo;
        document.querySelector(".brand-badge").prepend(image);
      }
      $("publicInfo").onclick = () =>
        openModal(
          info.settings?.Hospital || h?.name || "Selihom General Hospital",
          (info.settings?.["Homepage image"]
            ? `<img class="hospital-photo" alt="" src="${esc(info.settings["Homepage image"])}" referrerpolicy="no-referrer">`
            : "") +
            pairs({
              ...info.settings,
              Phone: info.settings?.Phone || h?.phone,
              Address: info.settings?.Address || h?.address,
              Email: info.settings?.Email || h?.email,
              Departments: info.departments.join(", "),
            }),
        );
      $("passwordHelp").onclick = () =>
        openModal(
          "Sign-in help",
          "<p>Contact your hospital administrator to reset your password. Employee accounts need approval before sign-in.</p>" +
            pairs({ Email: info.settings?.Email || h?.email, Phone: info.settings?.Phone || h?.phone }),
        );
    };
    $("hospital").onchange = run(refresh);
    $("registerEmployee").onclick = run(() =>
      form("register", action("Register", staffFields + ",Confirm password:password,Employee ID")),
    );
    await refresh();
  }

  function field(spec, options, values) {
    const [raw, type = "text"] = spec.split(":"),
      key = raw.replace(/\?$/, ""),
      required = !raw.endsWith("?");
    const attrs = `name="${esc(key)}" ${required ? "required" : ""}`,
      value = values[key] ?? "";
    let control;
    if (type === "results") {
      return values.Measurements.split("\n")
        .map((s) => s.trim())
        .filter(Boolean)
        .map(
          (name, i) =>
            `<label class="form-group">${esc(name)}<input required data-measure="${esc(name)}" name="measurement${i}" value="${esc(JSON.parse(values.Results || "{}")[name] || "")}"></label>`,
        )
        .join("");
    }
    if (type.startsWith("@") || type.includes("|")) {
      const list = type.startsWith("@")
        ? options[type.slice(1)] || []
        : type.split("|").map((id) => ({ id, label: id }));
      control = `<select ${attrs}><option value="">Select…</option>${list
        .map(
          (o) =>
            `<option value="${esc(o.id)}" ${String(o.id) === String(value) ? "selected" : ""}>${esc(o.label)}</option>`,
        )
        .join("")}</select>`;
    } else if (type === "notes")
      control = `<textarea ${attrs} rows="3" maxlength="4000" placeholder="${key === "Measurements" ? "One measurement per line, including unit and reference range" : ""}">${esc(value)}</textarea>`;
    else {
      const numeric = ["integer", "amount", "number"].includes(type);
      control = `<input ${attrs} type="${numeric ? "number" : type}" ${numeric ? `min="${type === "amount" ? 0 : type === "integer" ? 1 : 0.01}" step="${type === "integer" ? 1 : 0.01}"` : ""} value="${esc(value)}" ${type === "password" ? 'autocomplete="new-password"' : ""}>`;
    }
    return `<label class="form-group ${type === "notes" ? "span-2" : ""}">${esc(key)}${required ? ' <span class="req">*</span>' : ""}${control}</label>`;
  }

  async function form(key, a, row = {}, initial = {}) {
    const options = a.fields.includes("@") ? await get("options") : {};
    if (key === "personal")
      options.doctor = (personal ?? (await get("personal"))).doctors.map((d) => ({
        id: d.doctorId,
        label: d.fullName + " · " + d.scheduleDays,
      }));
    const values = { ...row.fields, ...initial };
    if (key === "profile")
      Object.assign(values, {
        "Full name": state.user.fullName,
        Email: menu.profile.email,
        Phone: menu.profile.phone,
      });
    const isCart = ["sales", "charges", "prescriptions"].includes(key) && a.name === "Create";
    const cart = [];
    const title = key === "register" ? "Employee registration" : modules.get(key).title;
    openModal(
      title + " · " + a.name,
      `
      ${row.id ? `<p>#${row.id} · ${esc(row.name || row.author)} ${statusBadge(row.status)}</p>` : ""}
      ${row.id && a.name !== "Edit" ? pairs(row.fields) : ""}
      ${key === "staff" && a.name === "Create" ? "<p>Link doctors to a physician record and patients to a patient record. Passwords require at least 10 characters.</p>" : ""}
      ${key === "hospitals" && a.name === "Create" ? "<p>Enter hospital details and the first administrator’s name and login.</p>" : ""}
      <form id="workForm"><div class="form-grid">${a.fields
        .split(",")
        .filter(Boolean)
        .map((f) => field(f, options, values))
        .join("")}</div>
      ${isCart ? '<div id="cart"></div>' + button("Add another item", 'id="moreItems"') : ""}
      <div id="estimate" class="subtext"></div><div class="modal-footer"><button type="button" class="btn btn-secondary" data-close-modal>Cancel</button>
      <button class="btn btn-primary" type="submit">${a.name === "Create" ? "Save" : esc(a.name)}</button></div></form>`,
    );
    const f = $("workForm");
    if (key === "personal") {
      const doctor = f.elements.namedItem("Doctor"),
        date = f.elements.namedItem("Date"),
        time = f.elements.namedItem("Time");
      date.min = todayIso();
      const slots = document.createElement("select");
      slots.name = "Time";
      slots.required = true;
      time.replaceWith(slots);
      const update = run(async () => {
        const d = doctor.value,
          day = date.value;
        slots.replaceChildren(new Option("Select a doctor and date", ""));
        if (!d || !day) return;
        const available = await get("slots?doctor=" + d + "&date=" + day);
        if (d !== doctor.value || day !== date.value) return;
        const future = available.filter((t) => new Date(day + "T" + t) > new Date());
        slots.replaceChildren(
          new Option(future.length ? "Select a time" : "No available times", ""),
          ...future.map((t) => new Option(t, t)),
        );
      });
      date.onchange = doctor.onchange = update;
      update();
    }
    if (key === "triage" && a.name === "Create") {
      const select = f.elements.namedItem("Visit");
      for (const option of [...select.options])
        if (option.value && !option.text.endsWith("WAITING_TRIAGE")) option.remove();
    }
    if (isCart) {
      const list = f.querySelector("select[name=Medicine],select[name=Service]");
      const search = document.createElement("input");
      search.type = "search";
      search.placeholder = "Filter available items";
      search.oninput = () => {
        for (const o of list.options)
          o.hidden = !!o.value && !o.text.toLowerCase().includes(search.value.toLowerCase());
      };
      list.before(search);
    }
    const shared = key === "sales" ? "Patient" : "Visit";
    const price = (v) =>
      Number(
        options[key === "sales" ? "pharmacy" : "services"]?.find((o) => String(o.id) === (v.Medicine || v.Service))
          ?.price || 0,
      ) *
        Number(v.Quantity || 0) -
      Number(v.Discount || 0);
    const drawCart = () => {
      $("cart").innerHTML = cart
        .map(
          (v, i) =>
            `<p>${esc(v["External medicine"] || v["Generic name"] || options[key === "sales" ? "pharmacy" : "services"].find((o) => String(o.id) === (v.Medicine || v.Service))?.label)} × ${esc(v.Quantity)} ${button("Remove", `data-remove="${i}"`)}</p>`,
        )
        .join("");
      f.elements.namedItem(shared).disabled = cart.length > 0;
      f.oninput();
    };
    if (isCart) {
      $("moreItems").onclick = () => {
        if (!f.reportValidity()) return;
        const line = Object.fromEntries(new FormData(f));
        line[shared] = f.elements.namedItem(shared).value;
        cart.push(line);
        f.reset();
        f.elements.namedItem(shared).value = line[shared];
        drawCart();
      };
      $("cart").onclick = (event) => {
        if (event.target.dataset.remove !== undefined) {
          cart.splice(Number(event.target.dataset.remove), 1);
          drawCart();
        }
      };
    }
    f.oninput = () => {
      const v = Object.fromEntries(new FormData(f));
      if (key === "surgery" && a.name === "Create") {
        const net =
          Object.keys(v)
            .filter((k) => k.endsWith(" fee"))
            .reduce((sum, k) => sum + Number(v[k]), 0) - Number(v.Discount);
        $("estimate").textContent = "Total $" + (net * (1 + Number(v["VAT percent"]) / 100)).toFixed(2);
      }
      if (v["Height cm"] && v["Weight kg"])
        $("estimate").textContent = "BMI " + ((v["Weight kg"] * 10000) / v["Height cm"] ** 2).toFixed(2);
      if (["sales", "charges"].includes(key)) {
        $("estimate").textContent = "Total $" + [...cart, v].reduce((sum, line) => sum + price(line), 0).toFixed(2);
      }
    };
    f.onsubmit = (event) => {
      event.preventDefault();
      submitModalForm(f, async () => {
        const fields = Object.fromEntries(new FormData(f));
        const measures = [...f.querySelectorAll("[data-measure]")];
        if (measures.length)
          fields.Results = JSON.stringify(Object.fromEntries(measures.map((n) => [n.dataset.measure, n.value])));
        const payload = {
          action: a.name,
          id: row.id,
          version: row.version,
          fields,
          hospital: Number($("hospital").value),
        };
        if (cart.length) {
          fields[shared] = f.elements.namedItem(shared).value;
          payload.items = [...cart, fields];
        }
        const result = await api(key === "register" ? "/api/register" : endpoint(key), {
          method: "POST",
          body: JSON.stringify(payload),
        });
        closeModal();
        if (key === "register") return showToast("Registration submitted for approval.");
        if (key === "profile") {
          await api("/api/auth/logout", { method: "POST" });
          location.reload();
          return;
        }
        if (key === "hospitals") await publicPortal();
        if (result.status)
          showToast("Gateway status · " + result.status, result.status === "Accepted" ? "success" : "error");
        else showToast("Saved successfully.");
        await loadAndRenderCurrentView();
      });
    };
  }

  function actionsFor(key, row) {
    if (key === "staff") {
      if (
        row.username === state.user.username ||
        (row.role === "Administrator" && state.user.role !== "Super Administrator")
      )
        return [];
      return [
        row.status === "Active"
          ? action("Deactivate")
          : action("Activate", row.role === "Employee" ? "Patient:@patient" : ""),
        ...(["Employee", "Patient"].includes(row.role)
          ? []
          : [
              action(
                "Assign role",
                "Role:" +
                  menu.roles.filter((r) => r !== "Patient").join("|") +
                  ",Department?:@department,Doctor?:@doctor",
              ),
            ]),
        ...(row.status === "Pending" ? [action("Reject")] : []),
        action("Reset password", "Password:password"),
      ];
    }
    if (key === "hospitals") return [action("Edit", branchFields), action(row.active ? "Stop" : "Reactivate")];
    return modules
      .get(key)
      .actions.filter(
        (a) =>
          a.name !== "Create" &&
          (a.from === "*" ? !closed.includes(row.status) : a.from.split("|").includes(row.status)),
      );
  }

  function details(row) {
    const fields = { ...row.fields };
    if (fields.Results) {
      Object.assign(fields, JSON.parse(fields.Results));
      delete fields.Results;
    }
    return pairs({ ...fields, Payment: row.payment, Author: row.author, Created: row.created });
  }

  async function showRow(key, row) {
    const isReferral = ["requestsMedical", "referrals"].includes(key);
    const approved = isReferral && ["Approved", "Completed"].includes(row.status);
    const editable = isReferral && menu.role === "Administrator";
    const files = editable ? await api("/api/files?list=1&id=" + row.id) : [];
    const title = modules.get(key).title;
    const letter = approved
      ? `<section class="letter"><h2>${esc(document.querySelector(".sidebar-brand").textContent)}</h2>
      <h3>Medical referral · ${esc(row.fields["Letter reference"])}</h3>
      ${pairs({ Patient: row.name, Dependent: row.fields["Dependent name"], To: row.fields["Partner name"], Reason: row.fields.Reason })}
      <p>${esc(row.fields["Letter text"])}</p><p>Approved by ${esc(row.fields["Approved by"])} · ${esc(row.fields["Approved on"])}</p></section>`
      : "";
    const attachment = editable
      ? `<div class="no-print"><h4>Administrative documents</h4>
      ${files.map((id) => `<a href="/api/files?id=${id}">PDF #${id}</a> `).join("")}
      <form id="uploadReferral"><input type="file" required accept="application/pdf" aria-label="Referral document">
      <button type="submit" class="btn btn-secondary">Attach PDF</button></form></div>`
      : "";
    const links =
      key === "visits" && !closed.includes(row.status)
        ? (row.status === "WAITING_TRIAGE"
            ? ["triage"]
            : ["consultations", "care", "lab", "imaging", "prescriptions", "charges", "referrals", "stays", "surgery"]
          ).filter(create)
        : [];
    const history = key === "visits" ? await get("history?patient=" + row.patient) : [];
    openModal(
      title + " #" + row.id,
      `
      ${letter}<div class="${approved ? "no-print" : ""}"><h3>${esc(row.name)} ${statusBadge(row.status)}</h3>${details(row)}</div>
      <div class="work-actions no-print">${links.map((k) => button(modules.get(k).title, `data-create="${k}"`)).join("")}</div>
      ${history
        .filter((r) => r.visit === row.id)
        .map((r) => `<h4>${esc(modules.get(r.kind).title)} · ${esc(r.status)}</h4>${details(r)}`)
        .join("")}
      ${attachment}
      <div class="modal-footer no-print">${row.patient && allowed("patients") && !["Cashier", "Accountant"].includes(menu.role) ? button("Patient history", 'id="goHistory"') : ""}
      ${button(approved ? "Print letter" : "Print / PDF", 'id="printItem"')}</div>`,
    );
    $("printItem").onclick = () => window.print();
    if ($("goHistory")) $("goHistory").onclick = () => openPatientDetailsModal(row.patient);
    $("modalBody")
      .querySelectorAll("[data-create]")
      .forEach(
        (btn) =>
          (btn.onclick = run(() => form(btn.dataset.create, create(btn.dataset.create), {}, { Visit: row.id }))),
      );
    if (editable)
      $("uploadReferral").onsubmit = (event) => {
        event.preventDefault();
        const f = event.currentTarget;
        submitModalForm(f, async () => {
          await api("/api/files?id=" + row.id, {
            method: "POST",
            headers: { "Content-Type": "application/pdf" },
            body: f.querySelector("input").files[0],
          });
          await showRow(key, row);
        });
      };
  }
  function normalize(key, r) {
    if (r.fields) return r;
    if (key === "staff")
      return {
        ...r,
        fields: {
          Role: r.role,
          Username: r.username,
          Email: r.email,
          Phone: r.phone,
          "Employee ID": r.employee,
          Department: r.department,
          Doctor: r.doctor,
          Patient: r.patient,
        },
      };
    if (key === "hospitals")
      return {
        ...r,
        status: r.active ? "Active" : "Stopped",
        fields: { Name: r.name, Email: r.email, Phone: r.phone, Address: r.address },
      };
    return { ...r, name: r.event || r.action, author: r.actor, status: "Logged", fields: { Subject: r.subject } };
  }

  function csv(key, rows) {
    const data = rows.map((r) => ({
      ID: r.id,
      Name: r.name,
      Status: r.status,
      Author: r.author,
      Date: r.created,
      Payment: r.payment,
      ...r.fields,
    }));
    const headers = [...new Set(data.flatMap(Object.keys))];
    const quote = (v) =>
      '"' +
      String(v ?? "")
        .replace(/^([\s]*[=+@-])/, "'$1")
        .replaceAll('"', '""') +
      '"';
    const text = [headers, ...data.map((r) => headers.map((h) => r[h]))]
      .map((line) => line.map(quote).join(","))
      .join("\r\n");
    const a = document.createElement("a");
    a.href = URL.createObjectURL(new Blob(["\uFEFF", text], { type: "text/csv;charset=utf-8" }));
    a.download = key + ".csv";
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 1000);
  }

  function summary(key, rows) {
    const groups = new Map();
    for (const r of rows) {
      const f = r.fields;
      let group = r.status;
      if (key === "consultations")
        group =
          f["Diagnosis name"] +
          " · " +
          f.Sex +
          " · " +
          (f.Age < 5 ? "0–4" : f.Age < 18 ? "5–17" : f.Age < 60 ? "18–59" : "60+");
      if (key === "sales") group = f["Medicine name"] + " · " + r.payment;
      if (key === "charges") group = f["Service name"] + " · " + r.payment;
      if (key === "expenses") group = f["Category name"] + " · " + r.status;
      const count = key === "sales" ? Number(f.Quantity) : 1;
      groups.set(group, (groups.get(group) || 0) + count);
    }
    const totals = rows
      .filter((r) => r.status !== "Archived")
      .reduce((n, r) => n + Number(r.fields.Total || r.fields.Amount || 0), 0);
    return `<strong>${rows.length} records</strong> ${totals ? " · $" + totals.toFixed(2) : ""}<div class="subtext">${[...groups].map(([g, n]) => esc(g) + " (" + n + ")").join(" · ")}</div>`;
  }

  async function render(key) {
    const main = $("mainContent");
    if (key === "overview") {
      main.innerHTML = '<div class="panel"><div class="panel-body work-actions" id="shortcuts"></div></div>';
      for (const item of [...menu.views, ...modules.keys()].filter(
        (k) => !["profile", "overview", "notices", "doctors", "departments"].includes(k),
      )) {
        const el = document.createElement("button");
        el.className = "btn btn-secondary";
        el.textContent = VIEW_META[item].title;
        el.onclick = () => navigateTo(item);
        $("shortcuts").append(el);
      }
      return overview();
    }
    if (key === "profile") {
      main.innerHTML = `<div class="panel"><div class="panel-body">${pairs({ "Full name": state.user.fullName, Username: state.user.username, Role: state.user.role })}</div></div>`;
      return;
    }
    if (key === "personal") {
      personal = await get(key);
      if (state.view !== key) return;
      main.innerHTML = `<div class="panel"><div class="panel-body"><h3>Appointments</h3>
        ${personal.appointments.map((a) => pairs({ Doctor: a.doctorName, Date: a.appointmentDate, Time: a.appointmentTime, Status: a.status })).join("") || "No appointments"}
        <h3>Verified results</h3>${personal.results.map(details).join("") || "No results"}
        <h3>Invoices</h3>${personal.bills.map((b) => pairs({ Invoice: b.invoiceNumber, Service: b.serviceDescription, Paid: b.amountPaid, Balance: b.outstandingBalance })).join("") || "No invoices"}
        <h3>Payment history</h3>${personal.payments.map((p) => pairs({ Invoice: p.invoice, Date: p.date, Amount: p.amount, Method: p.method })).join("") || "No payments"}</div></div>`;
      return;
    }
    const rows = (await get(key)).map((r) => normalize(key, r));
    if (state.view !== key) return;
    if (key === "visits") {
      const priority = (r) =>
        closed.includes(r.status) ? 9 : ["Immediate", "Urgent", "Standard", "Routine"].indexOf(r.fields.Priority);
      rows.sort((a, b) => priority(a) - priority(b) || a.id - b.id);
    }
    const statuses = [...new Set(rows.map((r) => r.status))];
    const filter = (selection[key] ??= { search: "", status: "" });
    main.innerHTML = `<div class="panel">
      <div class="panel-header"><h3>${esc(modules.get(key).title)}</h3><div class="work-actions no-print">
        ${menu.modules.some((m) => m.key === key) ? `<a class="btn btn-secondary btn-sm" href="/api/files?export=${key}">Excel · all</a>` : ""}
        ${button("Refresh", 'id="reloadRecords"')}${button("Export CSV", 'id="exportRecords"')}${button("Print / PDF", 'id="printRecords"')}</div></div>
      <div class="panel-body"><div class="toolbar no-print"><div class="toolbar-filters">
        <input class="search-input" id="recordSearch" type="search" placeholder="Search records..." value="${esc(filter.search)}">
        <select class="filter-select" id="recordStatus" aria-label="Status"><option value="">All statuses</option>${statuses.map((s) => `<option>${esc(s)}</option>`).join("")}</select>
        ${key === "visits" ? '<label><input id="emergencies" type="checkbox"> Emergency only</label>' : ""}</div></div>
        <div id="recordSummary"></div><div id="workRows" class="table-wrap"></div></div></div>`;
    $("recordStatus").value = statuses.includes(filter.status) ? filter.status : "";
    if ($("emergencies")) $("emergencies").checked = Boolean(filter.emergency);
    function draw() {
      filter.search = $("recordSearch").value;
      filter.status = $("recordStatus").value;
      filter.emergency = $("emergencies")?.checked;
      const visible = rows.filter(
        (r) =>
          (!filter.status || r.status === filter.status) &&
          (!filter.emergency || r.fields.Type === "Emergency") &&
          [r.id, r.author, r.name, r.created, r.status, r.payment, ...Object.values(r.fields)]
            .join(" ")
            .toLowerCase()
            .includes(filter.search.toLowerCase()),
      );
      $("recordSummary").innerHTML = summary(key, visible);
      $("exportRecords").onclick = () => csv(key, visible);
      $("workRows").innerHTML = visible.length
        ? `<table><thead><tr><th>Record</th><th>Details</th><th>Status</th><th>Recorded by</th><th class="no-print">Actions</th></tr></thead>
        <tbody>${visible
          .map((r, index) => {
            const f = r.fields,
              expired = f.Expiry && f.Expiry < todayIso();
            const text = Object.entries(f)
              .filter(([, v]) => v)
              .slice(0, 5)
              .map(([k, v]) => esc(k) + " · " + esc(String(v).slice(0, 85)))
              .join("<br>");
            return `<tr><td><span class="code-badge">#${r.id}</span><br><strong>${esc(r.name)}</strong><div class="subtext">${esc(r.created)}</div></td>
            <td class="work-text"><div class="no-print">${text}</div><div class="print-detail">${details(r)}</div></td>
            <td>${statusBadge(r.status)}${expired ? '<div class="badge badge-danger">Expired</div>' : ""}<br>${esc(r.payment)}</td><td>${esc(r.author)}</td>
            <td class="no-print"><div class="work-actions" data-index="${index}">${button("View", 'data-step="-1"')}
            ${actionsFor(key, r)
              .map((a, i) => button(a.name, `data-step="${i}"`))
              .join("")}</div></td></tr>`;
          })
          .join("")}</tbody></table>`
        : '<div class="empty-state">No matching records.</div>';
      $("workRows").onclick = run((event) => {
        const btn = event.target.closest("[data-step]");
        if (!btn) return;
        const row = visible[btn.parentNode.dataset.index];
        return btn.dataset.step === "-1" ? showRow(key, row) : form(key, actionsFor(key, row)[btn.dataset.step], row);
      });
    }
    $("recordSearch").oninput = draw;
    $("recordStatus").onchange = draw;
    if ($("emergencies")) $("emergencies").onchange = draw;
    $("reloadRecords").onclick = loadAndRenderCurrentView;
    $("printRecords").onclick = () => window.print();
    draw();
  }

  async function overview() {
    const view = state.view;
    const { overview: counts } = await get("menu");
    if (view !== state.view) return;
    $("mainContent").insertAdjacentHTML(
      "beforeend",
      `<div class="kpi-grid">${Object.entries(counts)
        .map(
          ([k, v]) =>
            `<div class="kpi-card blue"><div class="kpi-label">${esc(k)}</div><div class="kpi-value">${esc(v)}</div></div>`,
        )
        .join("")}</div>`,
    );
  }

  async function history(p) {
    const container = $("clinicalHistory");
    if (!container) return;
    const rows = custom("visits") ? await get("history?patient=" + p.patientId) : [];
    container.innerHTML =
      pairs({
        Membership: p.membership,
        Allergies: p.allergies,
        "National ID": p.nationalId,
        Insurance: p.insurance,
      }) +
      (create("visits") ? button("+ Start visit", 'id="startVisit"') : "") +
      rows
        .map(
          (r) =>
            `<details><summary>${esc(modules.get(r.kind)?.title)} #${r.id} · ${esc(r.status)} · ${esc(r.created)}</summary>${details(r)}</details>`,
        )
        .join("");
    if ($("startVisit"))
      $("startVisit").onclick = run(() => form("visits", create("visits"), {}, { Patient: p.patientId }));
  }

  async function calendar() {
    const date = new Date((state.filters.appointments.date || todayIso()) + "T12:00:00");
    date.setDate(1);
    const list = await api("/api/appointments");
    function draw() {
      const year = date.getFullYear(),
        month = date.getMonth();
      const days = new Date(year, month + 1, 0).getDate();
      const buttons = Array.from({ length: days }, (_, i) => {
        const day = year + "-" + String(month + 1).padStart(2, "0") + "-" + String(i + 1).padStart(2, "0");
        const count = list.filter(
          (a) => a.appointmentDate === day && !["Cancelled", "Declined"].includes(a.status),
        ).length;
        return `<button class="btn ${day === todayIso() ? "btn-primary" : "btn-secondary"}" data-day="${day}">${i + 1}<small>${count ? count + " booked" : " "}</small></button>`;
      });
      openModal(
        "Appointment calendar",
        `<div class="toolbar">${button("Previous", 'id="backMonth"')}<strong>${esc(date.toLocaleString("en", { month: "long", year: "numeric" }))}</strong>${button("Next", 'id="nextMonth"')}</div>
        <div class="month-days">${["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"].map((s) => "<strong>" + s + "</strong>").join("")}${"<span></span>".repeat(date.getDay())}${buttons.join("")}</div>`,
      );
      $("backMonth").onclick = () => {
        date.setMonth(month - 1);
        draw();
      };
      $("nextMonth").onclick = () => {
        date.setMonth(month + 1);
        draw();
      };
      $("modalBody")
        .querySelectorAll("[data-day]")
        .forEach(
          (btn) =>
            (btn.onclick = () => {
              closeModal();
              state.filters.appointments.date = btn.dataset.day;
              state.filters.appointments.search = state.filters.appointments.status = "";
              loadAndRenderCurrentView();
            }),
        );
    }
    draw();
  }
  function slots(appt) {
    const el = $("availableSlots");
    const load = run(async () => {
      const id = Number($("apDoctor").value),
        date = $("apDate").value;
      if (!id || !date) {
        el.textContent = "";
        return;
      }
      const available = await get("slots?doctor=" + id + "&date=" + date);
      if (!$("apDoctor") || Number($("apDoctor").value) !== id || $("apDate").value !== date) return;

      const doctor = state.doctors.find((d) => d.doctorId === id);
      el.innerHTML =
        esc(doctor?.scheduleDays) +
        "<br>" +
        (available.length
          ? `<select id="freeTimes" aria-label="Available slots"><option value="">Available times</option>${available.map((t) => `<option>${esc(t)}</option>`).join("")}</select>`
          : "No suggested slots");
      if ($("freeTimes"))
        $("freeTimes").onchange = () => {
          $("apTime").value = $("freeTimes").value;
        };
    });
    $("apDoctor").addEventListener("change", load);
    $("apDate").addEventListener("change", load);
    load();
  }
  return {
    deepLink,
    calendar: run(calendar),
    publicPortal,
    configure,
    permissions,
    custom,
    allowed,
    home,
    render,
    overview,
    history,
    slots,
  };
}
