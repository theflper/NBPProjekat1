const canvas = document.getElementById("partCanvas");
const context = canvas.getContext("2d");
const colors = ["#2e8b57", "#808080", "#87ceeb", "#f2cf5b"];
let width = Number(document.getElementById("partWidth").value);
let height = Number(document.getElementById("partHeight").value);
let cells = new Array(width * height).fill(3);

function drawEditor() {
    const cellSize = 60;
    canvas.width = width * cellSize;
    canvas.height = height * cellSize;
    for (let y = 0; y < height; y++) {
        for (let x = 0; x < width; x++) {
            const state = cells[y * width + x];
            context.fillStyle = colors[state];
            context.fillRect(x * cellSize, y * cellSize, cellSize, cellSize);
            context.strokeStyle = "#888";
            context.strokeRect(x * cellSize, y * cellSize, cellSize, cellSize);
            if (state === 1) {
                context.beginPath();
                context.moveTo(x * cellSize, y * cellSize);
                context.lineTo((x + 1) * cellSize, (y + 1) * cellSize);
                context.moveTo((x + 1) * cellSize, y * cellSize);
                context.lineTo(x * cellSize, (y + 1) * cellSize);
                context.strokeStyle = "#000";
                context.stroke();
            }
        }
    }
}

function changeDimensions() {
    const nextWidth = Number(document.getElementById("partWidth").value);
    const nextHeight = Number(document.getElementById("partHeight").value);
    const nextCells = new Array(nextWidth * nextHeight).fill(3);
    for (let y = 0; y < Math.min(height, nextHeight); y++) {
        for (let x = 0; x < Math.min(width, nextWidth); x++) {
            nextCells[y * nextWidth + x] = cells[y * width + x];
        }
    }
    width = nextWidth;
    height = nextHeight;
    cells = nextCells;
    drawEditor();
}

canvas.addEventListener("click", event => {
    const rect = canvas.getBoundingClientRect();
    const x = Math.floor((event.clientX - rect.left) * width / rect.width);
    const y = Math.floor((event.clientY - rect.top) * height / rect.height);
    const index = y * width + x;
    if (x >= 0 && x < width && y >= 0 && y < height) {
        cells[index] = (cells[index] + 1) % 4;
        drawEditor();
    }
});

document.getElementById("partWidth").addEventListener("change", changeDimensions);
document.getElementById("partHeight").addEventListener("change", changeDimensions);

document.getElementById("savePart").addEventListener("click", async () => {
    const message = document.getElementById("saveMessage");
    const naziv = document.getElementById("partName").value.trim();
    if (!naziv) {
        message.textContent = "Unesi naziv dela.";
        return;
    }
    try {
        const response = await fetch("/api/teren/delovi", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
                naziv,
                sirina: width,
                visina: height,
                gridBitMemorija: [...cells]
            })
        });
        const result = await response.json();
        if (!response.ok) throw new Error(result.poruka || `HTTP ${response.status}`);
        message.textContent = result.poruka;
    } catch (error) {
        message.textContent = `Čuvanje dela nije uspelo: ${error.message}`;
    }
});

drawEditor();
