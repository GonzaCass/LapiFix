// Generado por assets/icon.py: no editar a mano.
const GRID = [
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
];
const COLORS: Record<string, string> = { o: "#140f28", W: "#f8fafc", S: "#cbd5e1", D: "#94a3b8", l: "#c4b5fd", P: "#7c3aed", d: "#5b21b6", g: "#4ade80", Y: "#fde047", y: "#f59e0b" };

export const BrandIcon = ({ className }: { className?: string }) => (
  <svg viewBox="0 0 16 16" shapeRendering="crispEdges" className={className} aria-hidden>
    {GRID.flatMap((row, y) => [...row].map((c, x) => COLORS[c] && <rect key={`${x}-${y}`} x={x} y={y} width="1" height="1" fill={COLORS[c]} />))}
  </svg>
);
