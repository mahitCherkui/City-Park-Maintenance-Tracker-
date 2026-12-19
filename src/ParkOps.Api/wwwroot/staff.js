(function () {
  const $ = id => document.getElementById(id);
  let me = JSON.parse(sessionStorage.getItem("parkops.me") || "null");
  let crews = [];
  let selected = null;
  let routeMap, hotMap, routeLayer, hotLayer;

  const isSupervisor = () => me?.role === "Supervisor";

  async function login(e) {
    e.preventDefault();
    try {
      const t = await api.post("/api/auth/token", { username: $("user").value, password: $("pass").value });
      api.token = t.accessToken;
      me = { role: t.role, name: t.displayName };
      sessionStorage.setItem("parkops.token", t.accessToken);
      sessionStorage.setItem("parkops.me", JSON.stringify(me));
      start();
    } catch (err) {
      toast(err.status === 429 ? "Too many attempts; wait a minute." : "Sign in failed");
    }
  }

  function logout() {
    sessionStorage.clear();
    location.reload();
  }

  async function start() {
    $("login").classList.add("hidden");
    $("app").classList.remove("hidden");
    $("logout").classList.remove("hidden");
    $("who").textContent = `${me.name} (${me.role})`;
    if (isSupervisor()) $("opsLink").classList.remove("hidden");

    const cats = await api.get("/api/categories");
    $("fCategory").innerHTML += cats.map(c => `<option value="${c}">${humanize(c)}</option>`).join("");
    $("fStatus").innerHTML += ["Submitted", "Triaged", "Assigned", "InProgress", "Resolved", "Closed", "Rejected"]
      .map(s => `<option value="${s}">${humanize(s)}</option>`).join("");
    ["fStatus", "fCategory", "fBreached"].forEach(id => $(id).addEventListener("change", loadQueue));

    crews = await api.get("/api/staff/crews");
    $("crew").innerHTML = crews.map(c => `<option value="${c.id}">${esc(c.name)} (${c.openAssignments})</option>`).join("");

    routeMap = baseMap("routeMap");
    hotMap = baseMap("hotMap");
    $("plan").addEventListener("click", planRoute);
    $("hot").addEventListener("click", loadHotspots);

    await Promise.all([loadQueue(), loadKpis()]);
    if (isSupervisor()) loadHotspots(); else $("hot").disabled = true;
  }

  async function loadKpis() {
    if (!isSupervisor()) { $("kpis").classList.add("hidden"); return; }
    try {
      const s = await api.get("/api/staff/analytics/summary");
      const kpi = (v, l) => `<div class="kpi"><div class="v">${v ?? "—"}</div><div class="l">${l}</div></div>`;
      $("kpis").innerHTML =
        kpi(s.openTotal, "Open requests") +
        kpi(s.openSafetyHazards, "Open safety hazards") +
        kpi(s.breachedOpen, "Open past SLA") +
        kpi(s.slaCompliancePercentLast30Days != null ? `${s.slaCompliancePercentLast30Days}%` : null, "SLA met (30 days)");
    } catch (err) { toast(err.message); }
  }

  async function loadQueue() {
    const q = new URLSearchParams({ pageSize: "100" });
    if ($("fStatus").value) q.set("status", $("fStatus").value);
    if ($("fCategory").value) q.set("category", $("fCategory").value);
    if ($("fBreached").checked) q.set("breached", "true");
    try {
      const page = await api.get(`/api/staff/requests?${q}`);
      $("queue").innerHTML = page.items.map(r => `
        <tr class="selectable ${selected?.id === r.id ? "selected" : ""}" data-id="${r.id}">
          <td class="prio">${r.priorityScore}</td>
          <td>${humanize(r.category)} ${r.isSafetyHazard ? '<span class="pill hazard">hazard</span>' : ""}
              ${r.source === "Preventive" ? '<span class="pill prev">preventive</span>' : ""}
              ${r.reportCount > 1 ? `<span class="pill">×${r.reportCount}</span>` : ""}<div class="muted">${esc(r.trackingCode)}</div></td>
          <td>${esc(r.parkName ?? "Outside parks")}</td>
          <td><span class="pill">${humanize(r.status)}</span></td>
          <td>${when(r.slaDueAtUtc)} ${r.slaBreached ? '<span class="pill breach">breached</span>' : ""}</td>
        </tr>`).join("") || `<tr><td colspan="5" class="muted">Nothing here. Nice.</td></tr>`;
      $("queueMeta").textContent = `${page.total} matching`;
      document.querySelectorAll("#queue tr[data-id]").forEach(tr => tr.addEventListener("click", () => showDetail(tr.dataset.id)));
    } catch (err) {
      if (err.status === 401) logout();
      toast(err.message);
    }
  }

  async function showDetail(id) {
    const [r, history] = await Promise.all([api.get(`/api/staff/requests/${id}`), api.get(`/api/staff/requests/${id}/history`)]);
    selected = r;
    document.querySelectorAll("#queue tr").forEach(tr => tr.classList.toggle("selected", tr.dataset.id === id));

    const suggestions = isSupervisor() && r.status !== "Closed"
      ? await api.get(`/api/staff/requests/${id}/crew-suggestions`).catch(() => [])
      : [];
    $("detail").innerHTML = `
      <h2>${humanize(r.category)} · ${esc(r.trackingCode)}</h2>
      <p>${esc(r.description)}</p>
      <p class="muted">${esc(r.parkName ?? "Outside park boundaries")} · priority ${r.priorityScore} · ${r.reportCount} report(s)
        ${r.assignedCrewName ? `· crew: ${esc(r.assignedCrewName)}` : ""}</p>
      ${r.assetTag ? `<p class="muted">Asset <b>${esc(r.assetTag)}</b> ${esc(r.assetName ?? "")}${isSupervisor() ? ` · <a href="/ops/assets">failure history</a>` : ""}</p>` : ""}
      ${r.reporterContact ? `<p class="muted">Reporter contact: ${esc(r.reporterContact)}</p>` : ""}
      <label for="note">Note</label><textarea id="note" placeholder="Work done, reason, etc."></textarea>
      <div class="row" style="margin-top:8px">
        ${r.allowedTransitions.filter(s => s !== "Assigned" && s !== "Duplicate").map(s => `<button class="secondary" data-to="${s}">${humanize(s)}</button>`).join("")}
      </div>
      ${suggestions.length ? `
        <label for="assignTo">Assign crew (best match first)</label>
        <div class="row">
          <select id="assignTo" style="flex:1">${suggestions.map(c =>
            `<option value="${c.crewId}">${esc(c.crewName)} · score ${c.score}${c.fitsToday ? "" : " · over capacity"}</option>`).join("")}</select>
          <button id="assign">Assign</button>
        </div>
        <ul class="muted" id="why">${suggestions[0].reasons.map(x => `<li>${esc(x)}</li>`).join("")}</ul>` : ""}
      <h2 style="margin-top:16px">History</h2>
      <ul class="timeline">${history.map(h => `<li>${when(h.atUtc)} · <b>${esc(h.actor)}</b> ${humanize(h.type)}
        ${h.toStatus ? `→ ${humanize(h.toStatus)}` : ""} ${h.note ? `<div class="muted">${esc(h.note)}</div>` : ""}</li>`).join("")}</ul>`;

    $("detail").querySelectorAll("button[data-to]").forEach(b => b.addEventListener("click", () => transition(b.dataset.to)));
    $("assign")?.addEventListener("click", assign);
    $("assignTo")?.addEventListener("change", e => {
      const pick = suggestions.find(x => x.crewId === Number(e.target.value));
      $("why").innerHTML = pick.reasons.map(x => `<li>${esc(x)}</li>`).join("");
    });
  }

  async function transition(to) {
    try {
      await api.post(`/api/staff/requests/${selected.id}/status`, { status: to, note: $("note").value || null, concurrencyStamp: selected.concurrencyStamp });
      toast(`Moved to ${humanize(to)}`);
      await Promise.all([loadQueue(), loadKpis(), showDetail(selected.id)]);
    } catch (err) {
      toast(err.message);
      if (err.status === 409) showDetail(selected.id);
    }
  }

  async function assign() {
    try {
      await api.post(`/api/staff/requests/${selected.id}/assign`, { crewId: Number($("assignTo").value), note: $("note").value || null, concurrencyStamp: selected.concurrencyStamp });
      toast("Assigned");
      crews = await api.get("/api/staff/crews");
      await Promise.all([loadQueue(), showDetail(selected.id)]);
    } catch (err) { toast(err.message); }
  }

  async function planRoute() {
    const crew = crews.find(c => c.id === Number($("crew").value));
    try {
      const plan = await api.get(`/api/staff/crews/${crew.id}/route`);
      routeLayer?.remove();
      routeLayer = L.layerGroup().addTo(routeMap);
      const depot = [crew.depotLatitude, crew.depotLongitude];
      L.circleMarker(depot, { radius: 8, color: "#1d2a22" }).bindTooltip("Depot").addTo(routeLayer);
      const path = [depot, ...plan.stops.map(s => [s.latitude, s.longitude]), depot];
      L.polyline(path, { color: "#2f6b3f", weight: 4 }).addTo(routeLayer);
      plan.stops.forEach(s => L.marker([s.latitude, s.longitude], {
        icon: L.divIcon({ className: "", html: `<div class="pill" style="background:${s.willMissSla ? "#fbe4e2" : "#fff"};border:1px solid #2f6b3f">${s.sequence}</div>` })
      }).bindTooltip(`${s.sequence}. ${humanize(s.category)} (${esc(s.trackingCode)}) ETA ${when(s.arriveAtUtc)}`).addTo(routeLayer));
      if (plan.stops.length) routeMap.fitBounds(L.latLngBounds(path).pad(0.2));

      $("routeSummary").textContent =
        `${plan.stops.length} stops · ${plan.totalKm} km · ${Math.round(plan.totalMinutes)} min · ${plan.lateCount} late · planned by ${plan.source}`;
      $("routeList").innerHTML = plan.stops
        .map(s => `<li>${when(s.arriveAtUtc)} — ${humanize(s.category)} at ${esc(s.parkName ?? "?")}${s.willMissSla ? " (will miss SLA)" : ""}</li>`).join("");
      $("routeDeferred").textContent = plan.deferred.length
        ? `Deferred to tomorrow (shift full): ${plan.deferred.map(d => d.trackingCode).join(", ")}` : "";
    } catch (err) { toast(err.message); }
  }

  async function loadHotspots() {
    try {
      const res = await api.get("/api/staff/analytics/hotspots?minPoints=2&epsMeters=150");
      hotLayer?.remove();
      hotLayer = L.layerGroup().addTo(hotMap);
      res.hotspots.forEach(h => L.circle([h.center.lat, h.center.lon], {
        radius: Math.max(h.radius_meters, 40), color: "#b3261e", fillOpacity: 0.25
      }).bindTooltip(`#${h.cluster_id}: ${h.count} reports, weight ${h.total_weight}`).addTo(hotLayer));
      $("hotMeta").textContent = `${res.hotspots.length} hotspot(s), ${res.noise_count} isolated report(s)`;
    } catch (err) { $("hotMeta").textContent = err.message; }
  }

  $("login").addEventListener("submit", login);
  $("logout").addEventListener("click", logout);
  if (api.token && me) start().catch(() => logout());
})();
