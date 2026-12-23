let canvas = document.getElementById("terenCanvas");
let ctx = canvas.getContext("2d");
let M = 8, N = 8;
let bitMemorija = [];
let ostrva = [];
let obradaUtoku = Promise.resolve();
let istorijaAkcijaUToku = false;
let nivoiCache = null;
let izabraniNivo = null;
let pretragaNivoaZahtev = 0;
let tajmerPretrageNivoa = null;
let graphIslandIds = [];
let deoUPrevlačenju = null;
let pozicijaPregledaDela = null;
let pretragaDelovaZahtev = 0;
let tajmerPretrageDelova = null;
let osvezavanjeBackupaUtoku = false;
const sessionId = sessionStorage.getItem("terenSessionId") || crypto.randomUUID();
sessionStorage.setItem("terenSessionId", sessionId);
let istorijaId = `${sessionId}:grid:${crypto.randomUUID()}`;

// Inicijalizacija grida
async function inicijalizujGrid() {
    M = Math.max(7, Math.min(20, Number(document.getElementById("inputM").value) || 8));
    N = Math.max(7, Math.min(20, Number(document.getElementById("inputN").value) || 8));
    document.getElementById("inputM").value = M;
    document.getElementById("inputN").value = N;
    let ukupnoCelija = M * N;
    bitMemorija = new Array(ukupnoCelija).fill(0);
    ostrva = [];
    istorijaId = `${sessionId}:grid:${crypto.randomUUID()}`;
    resetujFormuAnalizeGrafa();
    await ocistiIstoriju();
    await osveziOstrva();
    await osveziBrojOstrvaGrafa(true);
    await osveziSkorasnjeDelove();
}

function vratiStanje(x, y) {
    return bitMemorija[y * M + x];
}

function postaviStanje(x, y, stanje) {
    bitMemorija[y * M + x] = stanje;
}

// Iscrtavanje grida i numeracije ostrva
function iscrtajTeren() {
    let celijaW = canvas.width / M;
    let celijaH = canvas.height / N;

    ctx.clearRect(0, 0, canvas.width, canvas.height);

    for (let y = 0; y < N; y++) {
        for (let x = 0; x < M; x++) {
            let st = vratiStanje(x, y);

            if (st === 0) ctx.fillStyle = "#2e8b57";
            else if (st === 1) ctx.fillStyle = "#808080";
            else if (st === 2) ctx.fillStyle = "#87ceeb";
            else ctx.fillStyle = "#f2cf5b";

            ctx.fillRect(x * celijaW, y * celijaH, celijaW, celijaH);
            ctx.strokeStyle = "#ccc";
            ctx.strokeRect(x * celijaW, y * celijaH, celijaW, celijaH);

            if (st === 1) {
                ctx.beginPath();
                ctx.moveTo(x * celijaW, y * celijaH);
                ctx.lineTo((x + 1) * celijaW, (y + 1) * celijaH);
                ctx.moveTo((x + 1) * celijaW, y * celijaH);
                ctx.lineTo(x * celijaW, (y + 1) * celijaH);
                ctx.strokeStyle = "#000";
                ctx.stroke();
            }
        }
    }

    if (deoUPrevlačenju && pozicijaPregledaDela) {
        const { x, y } = pozicijaPregledaDela;
        ctx.save();
        ctx.globalAlpha = 0.55;
        for (let dy = 0; dy < deoUPrevlačenju.visina; dy++) {
            for (let dx = 0; dx < deoUPrevlačenju.sirina; dx++) {
                const state = deoUPrevlačenju.gridBitMemorija[dy * deoUPrevlačenju.sirina + dx];
                if (state === 3) continue;
                ctx.fillStyle = bojeStanjaDela[state];
                ctx.fillRect((x + dx) * celijaW, (y + dy) * celijaH, celijaW, celijaH);
            }
        }
        ctx.restore();
        ctx.strokeStyle = "#ff9800";
        ctx.lineWidth = 3;
        ctx.strokeRect(x * celijaW, y * celijaH, deoUPrevlačenju.sirina * celijaW, deoUPrevlačenju.visina * celijaH);
        ctx.lineWidth = 1;
    }

    const r = Math.max(8, Math.min(14, Math.min(celijaW, celijaH) * 0.38));
    ostrva.forEach(o => {
        let cx = (o.minX + o.maxX + 1) * celijaW / 2;
        let cy = (o.minY + o.maxY + 1) * celijaH / 2;

        ctx.beginPath();
        ctx.arc(cx, cy, r, 0, 2 * Math.PI);
        ctx.fillStyle = "white";
        ctx.fill();
        ctx.strokeStyle = "black";
        ctx.stroke();

        ctx.fillStyle = "black";
        ctx.font = `bold ${Math.max(10, Math.round(r * 0.95))}px Segoe UI`;
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";
        ctx.fillText(o.id, cx, cy);
    });
}

function obradiKlik(e) {
    if (istorijaAkcijaUToku || (e.button !== 0 && e.button !== 2)) return;
    let rect = canvas.getBoundingClientRect();
    let x = Math.floor((e.clientX - rect.left) * M / rect.width);
    let y = Math.floor((e.clientY - rect.top) * N / rect.height);

    if (x >= 0 && x < M && y >= 0 && y < N) {
        let prethodnoGrid = [...bitMemorija];
        let novoStanje = e.button === 0 ? 2 : 1;
        postaviStanje(x, y, novoStanje);
        iscrtajTeren();
        osveziOstrva(prethodnoGrid);
    }
}

canvas.addEventListener("mousedown", obradiKlik);
canvas.addEventListener("dragover", e => {
    e.preventDefault();
    if (!deoUPrevlačenju) return;
    pozicijaPregledaDela = pozicijaDelaNaGridu(e, deoUPrevlačenju);
    iscrtajTeren();
});
canvas.addEventListener("dragleave", e => {
    if (e.relatedTarget && canvas.contains(e.relatedTarget)) return;
    pozicijaPregledaDela = null;
    iscrtajTeren();
});
canvas.addEventListener("drop", primeniPrevuceniDeo);
canvas.addEventListener("contextmenu", e => e.preventDefault());

async function osveziOstrva(prethodnoGrid = null) {
    let payload = {
        sirina: M,
        visina: N,
        gridBitMemorija: [...bitMemorija],
        istorijaId,
        prethodnoGridBitMemorija: prethodnoGrid
    };

    obradaUtoku = obradaUtoku.then(async () => {
        let res = await fetch("/api/teren/obradi-teren", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(payload)
        });
        if (!res.ok) throw new Error(`Obrada terena nije uspela: ${res.status}`);
        let data = await res.json();
        ostrva = data.ostrva;
    }).catch(err => console.error("Greška pri sinhronizaciji:", err));

    await obradaUtoku;
    iscrtajTeren();
}

async function ocistiIstoriju() {
    try {
        await fetch(`/api/teren/istorija/ocisti?istorijaId=${encodeURIComponent(istorijaId)}`, { method: "POST" });
    } catch (err) {
        console.error("Greška pri čišćenju istorije:", err);
    }
}

async function snimiNivo() {
    let naziv = document.getElementById("nazivNivoa").value.trim();
    if (!naziv) { alert("Unesite naziv nivoa!"); return; }

    let payload = { sirina: M, visina: N, gridBitMemorija: [...bitMemorija] };
    let res = await fetch(`/api/teren/snimi/${encodeURIComponent(naziv)}`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(payload)
    });
    let data = await res.json();
    if (!res.ok) {
        alert(data.poruka || "Čuvanje nivoa nije uspelo.");
        return;
    }
    zapamtiNazivNivoa(naziv);
    let stvarniPodaci = data.data ? data.data : data;
    ostrva = stvarniPodaci.ostrva || [];
    await osveziBrojOstrvaGrafa();
    iscrtajTeren();
    await osveziNivoBackupove();
    alert(data.poruka || "Nivo je uspešno sačuvan u Redis i Neo4j!");
}

async function snimiNivoAs() {
    let noviNaziv = prompt("Unesite novi naziv za čuvanje nivoa:", "Nivo_Kopija");
    if (noviNaziv) {
        document.getElementById("nazivNivoa").value = noviNaziv;
        await snimiNivo();
    }
}

function zapamtiNazivNivoa() {
    nivoiCache = null;
}

function prikaziNivoe(filter = "") {
    let lista = document.getElementById("levelList");
    let poruka = document.getElementById("levelListMessage");
    let pretraga = filter.trim().toLocaleLowerCase();
    let filtrirani = (nivoiCache || []).filter(naziv => naziv.toLocaleLowerCase().includes(pretraga));
    lista.replaceChildren();

    if (filtrirani.length === 0) {
        poruka.textContent = nivoiCache?.length ? "Nema rezultata pretrage." : "Nema sačuvanih nivoa.";
        return;
    }

    poruka.textContent = "";
    for (const naziv of filtrirani) {
        let opcija = document.createElement("button");
        opcija.type = "button";
        opcija.className = "level-option";
        opcija.setAttribute("role", "option");
        opcija.setAttribute("aria-selected", String(naziv === izabraniNivo));
        opcija.textContent = naziv;
        opcija.addEventListener("click", () => {
            izabraniNivo = naziv;
            document.querySelectorAll(".level-option").forEach(stavka => {
                stavka.setAttribute("aria-selected", String(stavka.textContent === izabraniNivo));
            });
            document.getElementById("openSelectedLevel").disabled = false;
            document.getElementById("deleteSelectedLevel").disabled = false;
        });
        lista.append(opcija);
    }
}

async function otvoriDijalogNivoa() {
    let dijalog = document.getElementById("openLevelDialog");
    let poruka = document.getElementById("levelListMessage");
    izabraniNivo = null;
    document.getElementById("openSelectedLevel").disabled = true;
    document.getElementById("deleteSelectedLevel").disabled = true;
    document.getElementById("levelSearch").value = "";
    dijalog.showModal();

    if (nivoiCache === null) {
        poruka.textContent = "Učitavanje nivoa...";
        try {
            let res = await fetch("/api/teren/nivoi");
            if (!res.ok) throw new Error(`Učitavanje spiska nije uspelo: ${res.status}`);
            nivoiCache = await res.json();
        } catch (err) {
            poruka.textContent = "Spisak nivoa trenutno nije dostupan.";
            console.error("Greška pri učitavanju spiska nivoa:", err);
            return;
        }
    }

    prikaziNivoe();
    document.getElementById("levelSearch").focus();
}

async function pretraziNivoe(pretraga) {
    const zahtev = ++pretragaNivoaZahtev;
    try {
        const query = pretraga ? `?pretraga=${encodeURIComponent(pretraga)}` : "";
        const res = await fetch(`/api/teren/nivoi${query}`);
        if (!res.ok) throw new Error(`Učitavanje nivoa nije uspelo: ${res.status}`);
        const rezultati = await res.json();
        if (zahtev !== pretragaNivoaZahtev) return;
        nivoiCache = rezultati;
        prikaziNivoe(pretraga);
    } catch (err) {
        if (zahtev !== pretragaNivoaZahtev) return;
        document.getElementById("levelListMessage").textContent = "Pretraga nivoa trenutno nije dostupna.";
        console.error("Greška pri pretrazi nivoa:", err);
    }
}

async function ucitajNivo(naziv = document.getElementById("nazivNivoa").value.trim()) {
    let res = await fetch(`/api/teren/ucitaj/${encodeURIComponent(naziv)}`);
    if (!res.ok) {
        alert("Nivo nije pronađen u bazi!");
        return false;
    }

    let data = await res.json();
    const sirina = Math.max(7, Math.min(20, data.sirina));
    const visina = Math.max(7, Math.min(20, data.visina));
    bitMemorija = new Array(sirina * visina).fill(0);
    for (let y = 0; y < Math.min(visina, data.visina); y++) {
        for (let x = 0; x < Math.min(sirina, data.sirina); x++) {
            bitMemorija[y * sirina + x] = data.gridBitMemorija[y * data.sirina + x];
        }
    }
    M = sirina; N = visina;
    ostrva = data.ostrva;
    document.getElementById("nazivNivoa").value = naziv;
    await osveziBrojOstrvaGrafa(true);
    istorijaId = `${sessionId}:nivo:${naziv}`;
    await ocistiIstoriju();
    if (sirina !== data.sirina || visina !== data.visina) {
        await osveziOstrva();
    }
    document.getElementById("inputM").value = M;
    document.getElementById("inputN").value = N;
    iscrtajTeren();
    return true;
}

document.getElementById("levelSearch").addEventListener("input", e => {
    clearTimeout(tajmerPretrageNivoa);
    const pretraga = e.target.value.trim();
    tajmerPretrageNivoa = setTimeout(() => pretraziNivoe(pretraga), 250);
});
document.getElementById("openSelectedLevel").addEventListener("click", async () => {
    if (!izabraniNivo) return;
    if (await ucitajNivo(izabraniNivo)) {
        document.getElementById("openLevelDialog").close();
    }
});
document.getElementById("deleteSelectedLevel").addEventListener("click", async () => {
    if (!izabraniNivo || !confirm(`Obrisati nivo „${izabraniNivo}“? Biće sačuvan u rezervnim kopijama.`)) return;
    try {
        const res = await fetch(`/api/teren/nivoi/${encodeURIComponent(izabraniNivo)}`, { method: "DELETE" });
        if (!res.ok) {
            const error = await res.json();
            throw new Error(error.poruka || `Brisanje nivoa nije uspelo: ${res.status}`);
        }
        izabraniNivo = null;
        nivoiCache = null;
        document.getElementById("deleteSelectedLevel").disabled = true;
        document.getElementById("openSelectedLevel").disabled = true;
        await otvoriOsvezenuListuNivoa();
        await osveziNivoBackupove();
    } catch (err) {
        alert(err.message || "Brisanje nivoa nije uspelo.");
    }
});

async function otvoriOsvezenuListuNivoa() {
    const pretraga = document.getElementById("levelSearch").value.trim();
    try {
        const query = pretraga ? `?pretraga=${encodeURIComponent(pretraga)}` : "";
        const res = await fetch(`/api/teren/nivoi${query}`);
        if (!res.ok) throw new Error(`Učitavanje nivoa nije uspelo: ${res.status}`);
        nivoiCache = await res.json();
        prikaziNivoe(pretraga);
    } catch (err) {
        document.getElementById("levelListMessage").textContent = "Spisak nivoa trenutno nije dostupan.";
        console.error("Greška pri osvežavanju nivoa:", err);
    }
}

async function osveziNivoBackupove() {
    if (osvezavanjeBackupaUtoku) return;
    osvezavanjeBackupaUtoku = true;
    const lista = document.getElementById("levelBackups");
    const poruka = document.getElementById("backupMessage");
    try {
        const res = await fetch("/api/teren/backup");
        if (!res.ok) throw new Error(`Učitavanje rezervnih kopija nije uspelo: ${res.status}`);
        const backups = await res.json();
        lista.replaceChildren();
        if (backups.length === 0) {
            poruka.textContent = "Prepisani i obrisani nivoi pojaviće se ovde.";
            return;
        }

        poruka.textContent = "";
        for (const backup of backups) {
            const kartica = document.createElement("div");
            kartica.className = "backup-item";
            const izvor = document.createElement("span");
            izvor.className = "backup-source";
            izvor.textContent = `Backup nivoa: ${backup.naziv}`;
            const naziv = document.createElement("input");
            naziv.className = "backup-name";
            naziv.type = "text";
            naziv.placeholder = "Ime kopije";
            naziv.maxLength = 60;
            naziv.setAttribute("aria-label", `Ime kopije za ${backup.naziv}`);
            const status = document.createElement("p");
            status.className = "backup-status";
            const odbrojavanje = document.createElement("span");
            odbrojavanje.dataset.expiresAt = String(Date.parse(backup.sacuvan) + 60000);
            const proveraNaziva = document.createElement("span");
            proveraNaziva.className = "backup-name-status";
            status.append(odbrojavanje, document.createTextNode(" · "), proveraNaziva);

            let proveraNazivaZahtev = 0;
            let tajmerProvereNaziva = null;
            naziv.addEventListener("input", () => {
                const zahtev = ++proveraNazivaZahtev;
                clearTimeout(tajmerProvereNaziva);
                const ime = naziv.value.trim();
                if (!ime) {
                    proveraNaziva.textContent = "";
                    return;
                }
                proveraNaziva.textContent = "Provera naziva…";
                tajmerProvereNaziva = setTimeout(async () => {
                    try {
                        const res = await fetch(`/api/teren/nivoi?pretraga=${encodeURIComponent(ime)}`);
                        if (!res.ok) throw new Error(`Provera naziva nije uspela: ${res.status}`);
                        const nivoi = await res.json();
                        if (zahtev !== proveraNazivaZahtev) return;
                        const postoji = nivoi.some(nivo => nivo === ime);
                        proveraNaziva.textContent = postoji
                            ? "Ovaj nivo već postoji; čuvanje će ga zameniti i napraviti njegov backup."
                            : "Ovaj naziv je slobodan.";
                    } catch (err) {
                        if (zahtev !== proveraNazivaZahtev) return;
                        proveraNaziva.textContent = "Naziv nije moguće proveriti.";
                        console.error("Greška pri proveri imena kopije:", err);
                    }
                }, 250);
            });

            const pregledWrap = document.createElement("div");
            pregledWrap.className = "backup-preview";
            const pregledDugme = document.createElement("button");
            pregledDugme.type = "button";
            pregledDugme.className = "backup-preview-button";
            pregledDugme.textContent = "◉";
            pregledDugme.title = "Pregled nivoa";
            pregledDugme.setAttribute("aria-label", `Pregled rezervne kopije ${backup.naziv}`);
            const popup = document.createElement("div");
            popup.className = "backup-preview-popup";
            const popupTekst = document.createElement("p");
            popupTekst.textContent = "Postavi kursor da prikažeš nivo.";
            const previewCanvas = document.createElement("canvas");
            popup.append(popupTekst, previewCanvas);
            pregledWrap.append(pregledDugme, popup);

            const pozicionirajPopup = () => {
                const r = pregledDugme.getBoundingClientRect();
                const popupW = 240;
                const left = Math.max(12, r.left - popupW - 8);
                const top = Math.min(window.innerHeight - 260, Math.max(12, r.top));
                popup.style.left = `${left}px`;
                popup.style.top = `${top}px`;
            };

            const otvoriPregled = () => {
                pozicionirajPopup();
                pregledWrap.classList.add("is-open");
                void ucitajPregledBackupa(backup.id, popupTekst, previewCanvas);
            };

            const zatvoriPregled = () => {
                pregledWrap.classList.remove("is-open");
            };

            pregledWrap.addEventListener("mouseenter", otvoriPregled);
            pregledWrap.addEventListener("mouseleave", zatvoriPregled);
            pregledWrap.addEventListener("focusin", otvoriPregled);
            pregledWrap.addEventListener("focusout", zatvoriPregled);

            const kopirajDugme = document.createElement("button");
            kopirajDugme.type = "button";
            kopirajDugme.className = "backup-save-copy";
            kopirajDugme.textContent = "Sačuvaj kopiju";
            kopirajDugme.addEventListener("click", () => sacuvajKopijuBackupa(backup.id, naziv.value, kopirajDugme));

            const odbaciDugme = document.createElement("button");
            odbaciDugme.type = "button";
            odbaciDugme.className = "backup-discard";
            odbaciDugme.textContent = "Odbaci";
            odbaciDugme.addEventListener("click", () => odbaciNivoBackup(backup.id));

            const akcije = document.createElement("div");
            akcije.className = "backup-actions";
            akcije.append(kopirajDugme, odbaciDugme);

            kartica.append(izvor, naziv, pregledWrap, akcije, status);
            lista.append(kartica);
        }
    } catch (err) {
        poruka.textContent = "Rezervne kopije trenutno nisu dostupne.";
        console.error("Greška pri učitavanju rezervnih kopija:", err);
    } finally {
        osvezavanjeBackupaUtoku = false;
        osveziOdbrojavanjeBackupova();
    }
}

async function ucitajPregledBackupa(id, poruka, previewCanvas) {
    if (previewCanvas.dataset.loaded === "true" || previewCanvas.dataset.loading === "true") return;
    previewCanvas.dataset.loading = "true";
    poruka.textContent = "Učitavanje nivoa...";
    try {
        const res = await fetch(`/api/teren/backup/${encodeURIComponent(id)}`);
        if (!res.ok) throw new Error(`Učitavanje pregleda nije uspelo: ${res.status}`);
        const backup = await res.json();
        nacrtajPregledNivoa(previewCanvas, backup.podaci);
        previewCanvas.dataset.loaded = "true";
        poruka.textContent = `${backup.podaci.sirina} × ${backup.podaci.visina}`;
    } catch (err) {
        poruka.textContent = "Pregled nije dostupan.";
        console.error("Greška pri pregledu rezervne kopije:", err);
    } finally {
        delete previewCanvas.dataset.loading;
    }
}

function nacrtajPregledNivoa(previewCanvas, nivo) {
    const velicinaCelije = Math.max(4, Math.floor(220 / Math.max(nivo.sirina, nivo.visina)));
    previewCanvas.width = nivo.sirina * velicinaCelije;
    previewCanvas.height = nivo.visina * velicinaCelije;
    previewCanvas.style.width = `${previewCanvas.width}px`;
    previewCanvas.style.height = `${previewCanvas.height}px`;
    const preview = previewCanvas.getContext("2d");
    for (let y = 0; y < nivo.visina; y++) {
        for (let x = 0; x < nivo.sirina; x++) {
            const stanje = nivo.gridBitMemorija[y * nivo.sirina + x];
            preview.fillStyle = ["#2e8b57", "#808080", "#87ceeb", "#f2cf5b"][stanje];
            preview.fillRect(x * velicinaCelije, y * velicinaCelije, velicinaCelije, velicinaCelije);
            preview.strokeStyle = "#ccc";
            preview.strokeRect(x * velicinaCelije, y * velicinaCelije, velicinaCelije, velicinaCelije);
            if (stanje === 1) {
                preview.beginPath();
                preview.moveTo(x * velicinaCelije, y * velicinaCelije);
                preview.lineTo((x + 1) * velicinaCelije, (y + 1) * velicinaCelije);
                preview.moveTo((x + 1) * velicinaCelije, y * velicinaCelije);
                preview.lineTo(x * velicinaCelije, (y + 1) * velicinaCelije);
                preview.strokeStyle = "#000";
                preview.stroke();
            }
        }
    }
}

async function sacuvajKopijuBackupa(id, naziv, dugme) {
    naziv = naziv.trim();
    if (!naziv || naziv.length > 60) {
        alert("Unesite ime kopije (najviše 60 znakova).");
        return;
    }
    dugme.disabled = true;
    try {
        const proveraRes = await fetch(`/api/teren/nivoi?pretraga=${encodeURIComponent(naziv)}`);
        if (!proveraRes.ok) throw new Error(`Provera naziva nije uspela: ${proveraRes.status}`);
        const nivoi = await proveraRes.json();
        if (nivoi.some(nivo => nivo === naziv) &&
            !confirm(`Nivo „${naziv}“ već postoji. Biće zamenjen, a njegova trenutna verzija ponuđena kao backup. Nastaviti?`)) {
            return;
        }

        const res = await fetch(`/api/teren/backup/${encodeURIComponent(id)}/kopija`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ naziv })
        });
        const data = await res.json();
        if (!res.ok) throw new Error(data.poruka || `Čuvanje kopije nije uspelo: ${res.status}`);
        nivoiCache = null;
        await ucitajNivo(naziv);
        await osveziNivoBackupove();
        alert(data.poruka);
    } catch (err) {
        alert(err.message || "Čuvanje kopije nije uspelo.");
    } finally {
        dugme.disabled = false;
    }
}

async function odbaciNivoBackup(id) {
    try {
        const res = await fetch(`/api/teren/backup/${encodeURIComponent(id)}`, { method: "DELETE" });
        if (!res.ok) {
            const error = await res.json();
            throw new Error(error.poruka || `Odbacivanje kopije nije uspelo: ${res.status}`);
        }
        await osveziNivoBackupove();
    } catch (err) {
        alert(err.message || "Odbacivanje kopije nije uspelo.");
    }
}

function osveziOdbrojavanjeBackupova() {
    let istekaoBackup = false;
    for (const odbrojavanje of document.querySelectorAll("[data-expires-at]")) {
        const preostalo = Number(odbrojavanje.dataset.expiresAt) - Date.now();
        if (preostalo <= 0) {
            odbrojavanje.textContent = "Backup je istekao.";
            if (odbrojavanje.dataset.refreshRequested !== "true") {
                odbrojavanje.dataset.refreshRequested = "true";
                odbrojavanje.closest(".backup-item")?.remove();
                istekaoBackup = true;
            }
            continue;
        }
        const sekunde = Math.ceil(preostalo / 1000);
        const minuti = Math.floor(sekunde / 60);
        const ostatakSekundi = sekunde % 60;
        odbrojavanje.textContent = `Preostalo za kopiranje: ${minuti}:${String(ostatakSekundi).padStart(2, "0")}`;
    }
    if (istekaoBackup) void osveziNivoBackupove();
}

const bojeStanjaDela = ["#2e8b57", "#808080", "#87ceeb", "#f2cf5b"];

function nacrtajPregledDela(canvasElement, deo, velicinaCelije = 20) {
    canvasElement.width = deo.sirina * velicinaCelije;
    canvasElement.height = deo.visina * velicinaCelije;
    canvasElement.style.width = `${deo.sirina * velicinaCelije}px`;
    canvasElement.style.height = `${deo.visina * velicinaCelije}px`;
    const pregled = canvasElement.getContext("2d");
    for (let y = 0; y < deo.visina; y++) {
        for (let x = 0; x < deo.sirina; x++) {
            pregled.fillStyle = bojeStanjaDela[deo.gridBitMemorija[y * deo.sirina + x]];
            pregled.fillRect(x * velicinaCelije, y * velicinaCelije, velicinaCelije, velicinaCelije);
            pregled.strokeStyle = "#ccc";
            pregled.strokeRect(x * velicinaCelije, y * velicinaCelije, velicinaCelije, velicinaCelije);
            if (deo.gridBitMemorija[y * deo.sirina + x] === 1) {
                pregled.beginPath();
                pregled.moveTo(x * velicinaCelije, y * velicinaCelije);
                pregled.lineTo((x + 1) * velicinaCelije, (y + 1) * velicinaCelije);
                pregled.moveTo((x + 1) * velicinaCelije, y * velicinaCelije);
                pregled.lineTo(x * velicinaCelije, (y + 1) * velicinaCelije);
                pregled.strokeStyle = "#000";
                pregled.stroke();
            }
        }
    }
}

function podesiPovlacenje(element, deo) {
    element.draggable = true;
    element.addEventListener("dragstart", e => {
        deoUPrevlačenju = deo;
        e.dataTransfer.setData("application/x-teren-deo", JSON.stringify(deo));
        e.dataTransfer.effectAllowed = "copy";
    });
    element.addEventListener("dragend", () => {
        deoUPrevlačenju = null;
        pozicijaPregledaDela = null;
        iscrtajTeren();
    });
}

async function pretraziDelove(pretraga = "") {
    const zahtev = ++pretragaDelovaZahtev;
    const poruka = document.getElementById("partSearchMessage");
    const lista = document.getElementById("partSearchResults");
    if (!pretraga) {
        lista.replaceChildren();
        poruka.textContent = "Unesi naziv da pretražiš sačuvane delove.";
        return;
    }

    poruka.textContent = "Pretraga delova...";
    try {
        const res = await fetch(`/api/teren/delovi?pretraga=${encodeURIComponent(pretraga)}`);
        if (!res.ok) throw new Error(`Pretraga delova nije uspela: ${res.status}`);
        const delovi = await res.json();
        if (zahtev !== pretragaDelovaZahtev) return;
        lista.replaceChildren();
        poruka.textContent = delovi.length
            ? `Pronađeno delova: ${delovi.length}. Prevuci deo na grid.`
            : "Nema pronađenih delova.";
        const velicinaCelije = 8;
        for (const deo of delovi) {
            const kartica = document.createElement("button");
            kartica.type = "button";
            kartica.className = "part-search-result";
            kartica.title = `Prevuci ${deo.naziv} na grid`;
            const pregled = document.createElement("canvas");
            nacrtajPregledDela(pregled, deo, velicinaCelije);
            const naziv = document.createElement("span");
            naziv.textContent = `${deo.naziv} (${deo.sirina}×${deo.visina})`;
            kartica.append(pregled, naziv);
            podesiPovlacenje(kartica, deo);
            lista.append(kartica);
        }
    } catch (err) {
        if (zahtev !== pretragaDelovaZahtev) return;
        poruka.textContent = "Pretraga delova trenutno nije dostupna.";
        console.error("Greška pri pretrazi delova:", err);
    }
}

async function osveziSkorasnjeDelove() {
    const lista = document.getElementById("recentPartsList");
    if (!lista) return;
    const poruka = document.getElementById("recentPartsMessage");
    try {
        const res = await fetch("/api/teren/delovi/skorasnji");
        if (!res.ok) throw new Error(`Učitavanje delova nije uspelo: ${res.status}`);
        const delovi = await res.json();
        lista.replaceChildren();
        if (delovi.length === 0) {
            poruka.textContent = "Delovi koje postaviš biće prikazani ovde.";
            return;
        }
        poruka.textContent = "";
        for (const deo of delovi) {
            const kartica = document.createElement("button");
            kartica.type = "button";
            kartica.className = "recent-part";
            kartica.title = `${deo.naziv} (${deo.sirina}×${deo.visina}) — prevuci na grid`;
            const pregled = document.createElement("canvas");
            nacrtajPregledDela(pregled, deo, 10);
            const naziv = document.createElement("span");
            naziv.textContent = `${deo.naziv} (${deo.sirina}×${deo.visina})`;
            kartica.append(pregled, naziv);
            podesiPovlacenje(kartica, deo);
            lista.append(kartica);
        }
    } catch (err) {
        poruka.textContent = "Nedavni delovi trenutno nisu dostupni.";
        console.error("Greška pri učitavanju nedavnih delova:", err);
    }
}

function pozicijaDelaNaGridu(e, deo) {
    const rect = canvas.getBoundingClientRect();
    const celijaW = canvas.width / M;
    const celijaH = canvas.height / N;
    const canvasX = (e.clientX - rect.left) * canvas.width / rect.width;
    const canvasY = (e.clientY - rect.top) * canvas.height / rect.height;
    const centarX = Math.floor(canvasX / celijaW + 0.5);
    const centarY = Math.floor(canvasY / celijaH + 0.5);
    return {
        x: Math.max(0, Math.min(M - deo.sirina, centarX - Math.floor(deo.sirina / 2))),
        y: Math.max(0, Math.min(N - deo.visina, centarY - Math.floor(deo.visina / 2)))
    };
}

async function primeniPrevuceniDeo(e) {
    e.preventDefault();
    if (istorijaAkcijaUToku) return;
    let deo;
    try {
        deo = JSON.parse(e.dataTransfer.getData("application/x-teren-deo")) || deoUPrevlačenju;
    } catch {
        deo = deoUPrevlačenju;
    }
    if (!deo) return;
    const { x, y } = pozicijaDelaNaGridu(e, deo);
    const poruka = document.getElementById("partSearchMessage");
    pozicijaPregledaDela = null;

    istorijaAkcijaUToku = true;
    const prethodnoGrid = [...bitMemorija];
    try {
        for (let dy = 0; dy < deo.visina; dy++) {
            for (let dx = 0; dx < deo.sirina; dx++) {
                const state = deo.gridBitMemorija[dy * deo.sirina + dx];
                if (state !== 3) {
                    postaviStanje(x + dx, y + dy, state);
                }
            }
        }
        iscrtajTeren();
        await osveziOstrva(prethodnoGrid);
        const res = await fetch(`/api/teren/delovi/${encodeURIComponent(deo.naziv)}/koriscen`, { method: "POST" });
        if (!res.ok) throw new Error(`Ažuriranje nedavnih delova nije uspelo: ${res.status}`);
        await osveziSkorasnjeDelove();
        poruka.textContent = `Deo „${deo.naziv}“ je postavljen na grid (ćelija ${x + 1}, ${y + 1}).`;
    } catch (err) {
        console.error("Greška pri postavljanju dela:", err);
        poruka.textContent = "Postavljanje dela nije uspelo.";
    } finally {
        istorijaAkcijaUToku = false;
    }
}

function resetujFormuAnalizeGrafa() {
    document.getElementById("cycleLength").value = "3";
    document.getElementById("pathStart").value = "1";
    document.getElementById("pathEnd").value = "2";
    document.getElementById("pathMaxSteps").value = "";
    document.getElementById("reachStart").value = "1";
    document.getElementById("reachMaxSteps").value = "3";

    document.getElementById("cyclesResult").textContent = "";
    document.getElementById("pathResult").textContent = "";
    document.getElementById("reachResult").textContent = "";
    document.getElementById("componentsResult").textContent = "";
    document.getElementById("degreeResult").textContent = "";
    document.getElementById("pathLimitInfo").textContent = "Automatski limit: 0 koraka";
}

function azurirajGraniceAnalize() {
    let brojOstrva = graphIslandIds.length;
    let cycleLength = document.getElementById("cycleLength");
    cycleLength.max = String(Math.max(3, brojOstrva));
    if (brojOstrva >= 3 && Number(cycleLength.value) > brojOstrva) {
        cycleLength.value = String(brojOstrva);
    }
    document.getElementById("cyclesButton").disabled = brojOstrva < 3;

    let pathStart = document.getElementById("pathStart");
    let pathEnd = document.getElementById("pathEnd");
    let reachStart = document.getElementById("reachStart");
    let najveciId = graphIslandIds.length ? Math.max(...graphIslandIds) : 1;
    pathStart.max = String(najveciId);
    pathEnd.max = String(najveciId);
    reachStart.max = String(najveciId);
    if (!graphIslandIds.includes(Number(pathStart.value)) && graphIslandIds.length) {
        pathStart.value = String(graphIslandIds[0]);
    }
    if (!graphIslandIds.includes(Number(pathEnd.value)) && graphIslandIds.length) {
        pathEnd.value = String(graphIslandIds[Math.min(1, graphIslandIds.length - 1)]);
    }
    if (!graphIslandIds.includes(Number(reachStart.value)) && graphIslandIds.length) {
        reachStart.value = String(graphIslandIds[0]);
    }
    let maxSteps = Math.max(0, brojOstrva - 1);
    let pathMaxSteps = document.getElementById("pathMaxSteps");
    pathMaxSteps.max = String(maxSteps);
    if (pathMaxSteps.value !== "" && Number(pathMaxSteps.value) > maxSteps) {
        pathMaxSteps.value = String(maxSteps);
    }
    document.getElementById("pathLimitInfo").textContent =
        `Automatski limit: ${maxSteps} koraka (${brojOstrva} ostrva)`;
    document.getElementById("pathButton").disabled = brojOstrva < 2;
    document.getElementById("reachButton").disabled = brojOstrva === 0;
    document.getElementById("componentsButton").disabled = brojOstrva === 0;
    document.getElementById("degreeButton").disabled = brojOstrva === 0;
}

async function osveziBrojOstrvaGrafa(resetujFormular = false) {
    if (resetujFormular) {
        resetujFormuAnalizeGrafa();
    }

    let naziv = document.getElementById("nazivNivoa").value.trim();
    graphIslandIds = [];
    if (!naziv) {
        azurirajGraniceAnalize();
        return;
    }

    try {
        let res = await fetch(`/api/teren/analiza/${encodeURIComponent(naziv)}/ostrva`);
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        let podaci = await res.json();
        graphIslandIds = podaci.islandIds;
    } catch (err) {
        console.error("Greška pri učitavanju ostrva iz Neo4j grafa:", err);
    }
    azurirajGraniceAnalize();
}

async function prikaziRezultatAnalize(outputId, url, formatiraj) {
    let izlaz = document.getElementById(outputId);
    izlaz.textContent = "Analiza u toku...";
    try {
        let res = await fetch(url);
        let podaci = await res.json();
        if (!res.ok) throw new Error(podaci.detail || podaci.title || `HTTP ${res.status}`);
        izlaz.textContent = formatiraj(podaci);
    } catch (err) {
        izlaz.textContent = `Analiza nije uspela: ${err.message}`;
    }
}

function nivoZaAnalizu() {
    return encodeURIComponent(document.getElementById("nazivNivoa").value.trim());
}

async function pronadjiCikluse() {
    await osveziBrojOstrvaGrafa();
    let duzina = Number(document.getElementById("cycleLength").value);
    if (!Number.isInteger(duzina) || duzina < 3 || duzina > graphIslandIds.length) {
        document.getElementById("cyclesResult").textContent = "Dužina mora biti između 3 i broja ostrva.";
        return;
    }
    let query = new URLSearchParams({ duzina: String(duzina), limit: "10" });
    prikaziRezultatAnalize(
        "cyclesResult",
        `/api/teren/analiza/${nivoZaAnalizu()}/ciklusi?${query}`,
        data => data.cycles.length
            ? `Ciklusi dužine ${data.requestedLength}:\n${data.cycles.map(ciklus => ciklus.join(" → ")).join("\n")}`
            : `Nema ciklusa dužine ${data.requestedLength}.`
    );
}

async function pronadjiNajkraciPut() {
    await osveziBrojOstrvaGrafa();
    let od = Number(document.getElementById("pathStart").value);
    let doOstrva = Number(document.getElementById("pathEnd").value);
    let maxKoraka = document.getElementById("pathMaxSteps").value;
    if (!graphIslandIds.includes(od) || !graphIslandIds.includes(doOstrva)) {
        document.getElementById("pathResult").textContent = "Izaberite ID-jeve ostrva iz sačuvanog nivoa.";
        return;
    }
    let query = new URLSearchParams({ od: String(od), doOstrva: String(doOstrva) });
    if (maxKoraka !== "") query.set("maxKoraka", maxKoraka);
    prikaziRezultatAnalize(
        "pathResult",
        `/api/teren/analiza/${nivoZaAnalizu()}/najkraci-put?${query}`,
        data => data.found
            ? `Najkraći put (${data.steps} koraka; limit ${data.maxSteps}): ${data.path.join(" → ")}`
            : `Put ne postoji unutar limita od ${data.maxSteps} koraka.`
    );
}

async function pronadjiDostiznostPoNivoima() {
    await osveziBrojOstrvaGrafa();
    const od = Number(document.getElementById("reachStart").value);
    const rawMax = Number(document.getElementById("reachMaxSteps").value);
    const maxKoraka = Math.max(1, Math.min(10, Number.isFinite(rawMax) ? rawMax : 1));
    document.getElementById("reachMaxSteps").value = String(maxKoraka);

    if (!graphIslandIds.includes(od)) {
        document.getElementById("reachResult").textContent = "Izaberite ID početnog ostrva iz sačuvanog nivoa.";
        return;
    }

    const query = new URLSearchParams({
        od: String(od),
        maxKoraka: String(maxKoraka)
    });

    prikaziRezultatAnalize(
        "reachResult",
        `/api/teren/analiza/${nivoZaAnalizu()}/dostiznost?${query}`,
        data => {
            const levels = Array.isArray(data.levels) ? data.levels : [];
            if (levels.length === 0) {
                return `Od ostrva ${data.startIslandId} nema dostižnih suseda u najviše ${data.maxSteps} koraka.`;
            }
            const redovi = levels.map((cvorovi, idx) => `Nivo ${idx + 1}: [${cvorovi.join(", ")}]`);
            return `Od ostrva ${data.startIslandId} (max ${data.maxSteps} koraka):\n${redovi.join("\n")}`;
        }
    );
}

function pronadjiKomponente() {
    prikaziRezultatAnalize(
        "componentsResult",
        `/api/teren/analiza/${nivoZaAnalizu()}/komponente`,
        data => {
            console.log("Odgovor /komponente:", data);

            const najveca = Array.isArray(data.largestComponent) ? data.largestComponent : [];
            if (najveca.length === 0) {
                return "Nema ostrva u izabranom nivou.";
            }

            /** @type {number[][]} */
            const ostale = Array.isArray(data.otherComponents)
                ? data.otherComponents.filter(Array.isArray)
                : [];

            let tekst = `Najveća povezana komponenta (${najveca.length}): [${najveca.join(", ")}]`;

            if (ostale.length > 0) {
                const redovi = ostale.map(
                    (komp, i) => `${i + 1}. (${komp.length}): [${komp.join(", ")}]`
                );
                tekst += `\nOstale komponente:\n${redovi.join("\n")}`;
            } else {
                tekst += "\nOstale komponente: nema";
            }

            return tekst;
        }
    );
}

function pronadjiNajveciStepen() {
    prikaziRezultatAnalize(
        "degreeResult",
        `/api/teren/analiza/${nivoZaAnalizu()}/najveci-stepen`,
        data => `Najveći stepen je ${data.degree}; ostrva: ${data.islandIds.join(", ")}`
    );
}

async function analizirajNivo() {
    let naziv = document.getElementById("nazivNivoa").value.trim();
    let div = document.getElementById("rezultat");
    if (!naziv) {
        div.textContent = "Unesite naziv nivoa!";
        return;
    }
    try {
        let res = await fetch(`/api/teren/analiza/${encodeURIComponent(naziv)}`);
        let text = await res.text();
        let data = text ? JSON.parse(text) : {};
        if (!res.ok) {
            div.textContent = data.detail || data.title || data.poruka || `Greška na serveru (${res.status}).`;
            return;
        }
        if (data.uspesno) {
            div.innerHTML = "Pronađen Hamiltonov put: <br>" + data.putanja.join(" ➔ ");
        } else {
            div.innerHTML = "Hamiltonov put ne postoji u ovom nivou!";
        }
    } catch (err) {
        div.textContent = `Analiza nije uspela: ${err.message}`;
    }
}

document.addEventListener("keydown", function(e) {
    if (e.ctrlKey || e.metaKey) {
        if (e.key === 's' || e.key === 'S') {
            e.preventDefault();
            if (e.shiftKey) snimiNivoAs();
            else snimiNivo();
        } else if (e.key === 'o' || e.key === 'O') {
            e.preventDefault();
            otvoriDijalogNivoa();
        } else if (e.key === 'z' || e.key === 'Z') {
            e.preventDefault();
            izvrsiUndo();
        } else if (e.key === 'y' || e.key === 'Y') {
            e.preventDefault();
            izvrsiRedo();
        }
    }
});
document.getElementById("nazivNivoa").addEventListener("change", () => osveziBrojOstrvaGrafa(true));
document.getElementById("partSearch").addEventListener("input", e => {
    clearTimeout(tajmerPretrageDelova);
    const pretraga = e.target.value.trim();
    if (!pretraga) {
        pretraziDelove();
        return;
    }
    tajmerPretrageDelova = setTimeout(() => pretraziDelove(pretraga), 250);
});

async function izvrsiUndo() {
    await izvrsiIstorijskiKorak("undo");
}

async function izvrsiRedo() {
    await izvrsiIstorijskiKorak("redo");
}

async function izvrsiIstorijskiKorak(akcija) {
    if (istorijaAkcijaUToku) return;
    istorijaAkcijaUToku = true;
    try {
        await obradaUtoku;
        let res = await fetch(`/api/teren/${akcija}`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
                sirina: M,
                visina: N,
                gridBitMemorija: [...bitMemorija],
                istorijaId
            })
        });
        if (!res.ok) {
            let error = await res.json();
            if (res.status !== 400) throw new Error(error.poruka || `Akcija ${akcija} nije uspela`);
            return;
        }
        let data = await res.json();
        M = data.sirina; N = data.visina;
        bitMemorija = data.gridBitMemorija;
        ostrva = data.ostrva || [];
        azurirajGraniceAnalize();
        document.getElementById("inputM").value = M;
        document.getElementById("inputN").value = N;
        iscrtajTeren();
    } catch (err) {
        console.error(`Greška pri ${akcija}:`, err);
    } finally {
        istorijaAkcijaUToku = false;
    }
}

inicijalizujGrid();
osveziBrojOstrvaGrafa();
osveziNivoBackupove();
setInterval(osveziOdbrojavanjeBackupova, 1000);