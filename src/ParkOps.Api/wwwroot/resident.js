(async function () {
  const map = baseMap("map");
  let marker = null;
  let point = null;

  // Outline parks so residents can see the boundaries.
  try {
    const parks = await api.get("/api/parks");
    parks.forEach(p => L.circleMarker([p.centerLatitude, p.centerLongitude], { radius: 6, color: "#2f6b3f" })
      .bindTooltip(`${esc(p.name)} · ${p.openRequests} open`).addTo(map));
  } catch { /* map still works without overlays */ }

  const cats = await api.get("/api/categories");
  document.getElementById("category").innerHTML = cats.map(c => `<option value="${c}">${humanize(c)}</option>`).join("");

  function place(lat, lng) {
    point = { lat, lng };
    if (marker) marker.setLatLng(point); else marker = L.marker(point, { draggable: true }).addTo(map)
      .on("dragend", e => place(e.target.getLatLng().lat, e.target.getLatLng().lng));
    document.getElementById("where").textContent = `Location: ${lat.toFixed(5)}, ${lng.toFixed(5)}`;
    document.getElementById("submit").disabled = false;
  }
  map.on("click", e => place(e.latlng.lat, e.latlng.lng));
  document.getElementById("locate").addEventListener("click", () =>
    navigator.geolocation?.getCurrentPosition(
      pos => { place(pos.coords.latitude, pos.coords.longitude); map.setView([pos.coords.latitude, pos.coords.longitude], 17); },
      () => toast("Could not get your location")));

  document.getElementById("report").addEventListener("submit", async e => {
    e.preventDefault();
    if (!point) return;
    const btn = document.getElementById("submit");
    btn.disabled = true;
    try {
      const r = await api.post("/api/requests", {
        category: document.getElementById("category").value,
        description: document.getElementById("description").value,
        latitude: point.lat,
        longitude: point.lng,
        isSafetyHazard: document.getElementById("hazard").checked,
        reporterContact: document.getElementById("contact").value || null,
      });
      const box = document.getElementById("result");
      box.classList.remove("hidden");
      box.innerHTML = r.mergedWithExistingReport
        ? `<p>Thanks! Someone already reported this, so we added your report to it. That moves it up our list.</p><p>Tracking code <span class="code">${esc(r.trackingCode)}</span></p>`
        : `<p>Thanks! Your report was received${r.parkName ? ` for <b>${esc(r.parkName)}</b>` : ""}.</p><p>Tracking code <span class="code">${esc(r.trackingCode)}</span></p><p class="muted">Target fix by ${when(r.slaDueAtUtc)}</p>`;
      document.getElementById("code").value = r.trackingCode;
      document.getElementById("description").value = "";
    } catch (err) {
      toast(err.status === 429 ? "Too many reports from this device. Please wait a minute." : err.message);
    } finally {
      btn.disabled = false;
    }
  });

  document.getElementById("track").addEventListener("submit", async e => {
    e.preventDefault();
    const out = document.getElementById("status");
    try {
      const r = await api.get(`/api/requests/${encodeURIComponent(document.getElementById("code").value.trim())}`);
      out.innerHTML = `<p><b>${humanize(r.category)}</b>${r.parkName ? ` at ${esc(r.parkName)}` : ""}: <span class="pill">${humanize(r.status)}</span></p>
        <p class="muted">${r.reportCount} report(s)</p>
        <ul class="timeline">${r.timeline.map(t => `<li>${when(t.atUtc)} — ${humanize(t.status ?? t.type)}</li>`).join("")}</ul>`;
    } catch (err) {
      out.innerHTML = `<p class="muted">${err.status === 404 ? "No report with that code." : esc(err.message)}</p>`;
    }
    out.classList.remove("hidden");
  });

  // Links in notification emails/SMS open the page with ?code=PK-XXXXXXXX: look it up straight away.
  const linked = new URLSearchParams(location.search).get("code");
  if (linked && /^PK-[A-Z0-9]{8}$/i.test(linked)) {
    document.getElementById("code").value = linked.toUpperCase();
    document.getElementById("track").requestSubmit();
    document.getElementById("track").scrollIntoView({ behavior: "smooth" });
  }
})();
