const pages = Array.from(document.querySelectorAll(".page"));
const navButtons = Array.from(document.querySelectorAll("[data-page]"));
const breadcrumb = document.getElementById("breadcrumb");
const sidebar = document.getElementById("sidebar");
const toast = document.getElementById("toast");
const dialog = document.getElementById("demoDialog");
const dialogTitle = document.getElementById("dialogTitle");
let toastTimer;
const pageTitles = {
  overview: "Ringkasan",
  devices: "Perangkat",
  sessions: "Sesi",
  transfers: "Transfer file",
  security: "Keamanan",
  settings: "Pengaturan",
};

function showPage(name) {
  const target = document.getElementById(`page-${name}`);
  if (!target) return;

  pages.forEach((page) => page.classList.toggle("active", page === target));
  document.querySelectorAll(".main-nav .nav-link").forEach((button) => {
    button.classList.toggle("active", button.dataset.page === name);
  });
  breadcrumb.textContent = pageTitles[name] || "Ringkasan";
  sidebar.classList.remove("open");
  window.scrollTo({ top: 0, behavior: "smooth" });
}

function showDemo(title) {
  dialogTitle.textContent = `${title} — belum tersedia`;
  dialog.showModal();
}

navButtons.forEach((button) => {
  button.addEventListener("click", () => showPage(button.dataset.page));
});

document.querySelectorAll("[data-demo]").forEach((button) => {
  button.addEventListener("click", () => showDemo(button.dataset.demo));
});

document.getElementById("dialogClose").addEventListener("click", () => dialog.close());
document.getElementById("dialogOk").addEventListener("click", () => dialog.close());
dialog.addEventListener("click", (event) => {
  if (event.target === dialog) dialog.close();
});

document.getElementById("menuButton").addEventListener("click", () => {
  sidebar.classList.toggle("open");
});

document.getElementById("bitrateMode").addEventListener("change", (event) => {
  document.getElementById("customBitrate").classList.toggle("hidden", event.target.value !== "custom");
});

document.getElementById("deviceSearch").addEventListener("input", (event) => {
  const query = event.target.value.trim().toLowerCase();
  const devices = Array.from(document.querySelectorAll(".searchable"));
  let visibleCount = 0;

  devices.forEach((device) => {
    const matches = device.dataset.name.includes(query);
    device.classList.toggle("hidden", !matches);
    if (matches) visibleCount += 1;
  });
  document.getElementById("noResults").style.display = visibleCount ? "none" : "block";
});

document.querySelectorAll(".settings-tabs a").forEach((link) => {
  link.addEventListener("click", (event) => {
    const section = document.querySelector(link.getAttribute("href"));
    if (!section) return;
    event.preventDefault();
    section.scrollIntoView({ behavior: "smooth", block: "start" });
  });
});

document.querySelectorAll(".switch input, .settings-panel select, .settings-panel input[type=number]").forEach((control) => {
  control.addEventListener("change", () => {
    toast.textContent = "Pilihan disimpan di antarmuka prototipe saja.";
    toast.classList.add("show");
    window.clearTimeout(toastTimer);
    toastTimer = window.setTimeout(() => toast.classList.remove("show"), 2300);
  });
});
