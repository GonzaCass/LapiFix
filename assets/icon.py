"""Ícono pixel-art de LapiFix: genera icon.ico, icon.png y BrandIcon.tsx desde una sola grilla."""
from pathlib import Path
from PIL import Image

GRID = [
    "........ooooo...",
    "..oo...oWWWo....",
    ".oggo.oWWSo.....",
    "oggggooWSSo..oo.",
    "oggggooWSSooooWo",
    ".oggo.oWSSSSoWSo",
    "..oo..oWSSSSSSDo",
    ".....oYWSSSSSSDo",
    "....olPyDSSSSDo.",
    "...olPPPyDDDDo..",
    "..olPPPdoooooo..",
    ".olPPPdo...oYo..",
    "olPPPdo...oYyyo.",
    "olPPdo.....oyo..",
    "oddddo......o...",
    ".oooo...........",
]
COLORS = {"o": "#140f28", "W": "#f8fafc", "S": "#cbd5e1", "D": "#94a3b8", "l": "#c4b5fd", "P": "#7c3aed", "d": "#5b21b6", "g": "#4ade80", "Y": "#fde047", "y": "#f59e0b"}
assert len(GRID) == 16 and all(len(row) == 16 for row in GRID)

here = Path(__file__).parent
image = Image.new("RGBA", (16, 16))
for y, row in enumerate(GRID):
    for x, c in enumerate(row):
        if c != ".":
            image.putpixel((x, y), tuple(int(COLORS[c][i:i + 2], 16) for i in (1, 3, 5)) + (255,))
sizes = [16, 24, 32, 48, 64, 128, 256]
frames = [image.resize((s, s), Image.NEAREST) for s in sizes]
frames[-1].save(here / "icon.ico", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
image.resize((512, 512), Image.NEAREST).save(here / "icon.png")

rows = "\n".join(f'  "{row}",' for row in GRID)
colors = ", ".join(f'{k}: "{v}"' for k, v in COLORS.items())
(here / "../web/src/BrandIcon.tsx").write_text(f'''// Generado por assets/icon.py: no editar a mano.
const GRID = [
{rows}
];
const COLORS: Record<string, string> = {{ {colors} }};

export const BrandIcon = ({{ className }}: {{ className?: string }}) => (
  <svg viewBox="0 0 16 16" shapeRendering="crispEdges" className={{className}} aria-hidden>
    {{GRID.flatMap((row, y) => [...row].map((c, x) => COLORS[c] && <rect key={{`${{x}}-${{y}}`}} x={{x}} y={{y}} width="1" height="1" fill={{COLORS[c]}} />))}}
  </svg>
);
''', encoding="utf-8", newline="\n")
