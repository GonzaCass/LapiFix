import { Activity, ArrowDown, ArrowUp, Cpu, FileSearch, Gauge, HardDrive, Layers, MemoryStick, Network, Pause, Play, Stethoscope, Wrench, type LucideIcon } from "lucide-react";
import { useEffect, useState } from "react";
import { open, percent, useApp, type Sample } from "../api";
import { toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { dec, fmtBytes } from "../kit/lib";
import { Button, Card, Empty, Loading, Progress, Table } from "../kit/ui";

const POINTS = 60;
type Point = { cpu: number | null; ram: number | null };

export function HomeView() {
  const { info, page, go } = useApp();
  const [sample, setSample] = useState<Sample | null>(null);
  const [history, setHistory] = useState<Point[]>([]);
  const [paused, setPaused] = useState(false);

  useEffect(() => {
    if (paused || page !== "home") return;
    let alive = true;
    let timer = 0;
    const read = async () => {
      if (!document.hidden) {
        try {
          const next = await invoke<Sample>("Sample");
          if (!alive) return;
          setSample(next);
          setHistory(h => [...h, { cpu: next.cpu, ram: next.ram }].slice(-POINTS));
        } catch (e) { if (!alive) return; toastError(e); setPaused(true); return; }
      }
      timer = window.setTimeout(read, 1000);
    };
    setHistory([]);
    invoke("ResetMonitor").then(() => { if (alive) read(); }).catch(toastError);
    return () => { alive = false; clearTimeout(timer); };
  }, [paused, page]);

  const system = sample?.volumes.find(v => v.system);
  return (
    <div className="grid gap-4">
      <div className="grid grid-cols-3 gap-4">
        <Meter icon={Cpu} label="Procesador" value={sample?.cpu} detail={`${info.cores} núcleos lógicos`} />
        <Meter icon={MemoryStick} label="Memoria" value={sample?.ram} detail={sample ? `${fmtBytes(sample.usedMemory)} de ${fmtBytes(sample.totalMemory)}` : "Leyendo…"} />
        <Meter icon={HardDrive} label="Disco del sistema" value={system?.usedPercent} detail={system ? `${fmtBytes(system.free)} libres en ${system.root.replace("\\", "")}` : "Leyendo…"} />
      </div>
      <div className="grid grid-cols-[minmax(0,1.7fr)_minmax(0,1fr)] gap-4">
        <Card title="Último minuto" icon={<Activity />} action={
          <Button size="sm" variant="ghost" icon={paused ? <Play /> : <Pause />} onClick={() => setPaused(!paused)}>{paused ? "Reanudar" : "Pausar"}</Button>
        }>
          <Chart points={history} />
        </Card>
        <Card title="Accesos directos" icon={<Stethoscope />}>
          <div className="grid gap-2 [&>button]:justify-start">
            <Button icon={<Gauge />} onClick={() => go("optimize")}>Ver qué se puede optimizar</Button>
            <Button icon={<Wrench />} onClick={() => go("repair", "")}>Reparar Windows</Button>
            <Button icon={<FileSearch />} onClick={() => go("storage")}>Buscar qué ocupa espacio</Button>
            <Button icon={<Activity />} onClick={() => go("capture")}>Diagnosticar tirones</Button>
            <Button icon={<Stethoscope />} onClick={() => open("troubleshoot")}>Solucionadores de Windows</Button>
            <Button icon={<Layers />} onClick={() => open("taskmgr")}>Administrador de tareas</Button>
          </div>
        </Card>
      </div>
      <div className="grid grid-cols-2 gap-4">
        <Card title="Unidades" icon={<HardDrive />}>
          {!sample ? <Loading /> : sample.volumes.length === 0 ? <Empty>No se detectaron unidades fijas.</Empty> : (
            <div className="grid gap-3.5">
              {sample.volumes.map(v => (
                <div key={v.root}>
                  <div className="mb-1.5 flex justify-between gap-3 text-[13px]"><span className="truncate font-medium">{v.root.replace("\\", "")} {v.label}</span><span className="shrink-0 text-muted">{fmtBytes(v.free)} libres de {fmtBytes(v.total)}</span></div>
                  <Progress value={v.usedPercent} tone={tone(v.usedPercent)} />
                </div>
              ))}
            </div>
          )}
        </Card>
        <Card title="Red" icon={<Network />} action={sample && (
          <span className="flex gap-3 text-[12.5px] tabular-nums [&_svg]:mr-1 [&_svg]:inline [&_svg]:size-3.5">
            <span><ArrowDown className="text-ok" />{rate(sample.download)}</span><span><ArrowUp className="text-accent" />{rate(sample.upload)}</span>
          </span>
        )}>
          {!sample ? <Loading /> : sample.adapters.length === 0 ? <Empty>No hay adaptadores activos.</Empty> : (
            <div className="selectable grid gap-3 text-[13px]">
              {sample.adapters.map(a => (
                <div key={a.name + a.address}>
                  <div className="font-medium">{a.name} <span className="text-muted">{a.address}</span></div>
                  <div className="text-[12.5px] break-words text-subtle">Puerta de enlace {a.gateway} · DNS {a.dns || "—"}</div>
                </div>
              ))}
            </div>
          )}
        </Card>
      </div>
      <Card title="Procesos con más actividad" icon={<Cpu />}>
        {!sample ? <Loading /> : (
          <Table head={["Proceso", "PID", "CPU", "Memoria"]}>
            {sample.processes.map(p => (
              <tr key={p.id} className="tabular-nums"><td className="font-medium">{p.name}</td><td className="text-subtle">{p.id}</td><td>{p.cpu == null ? "–" : `${dec(p.cpu)}%`}</td><td>{fmtBytes(p.memory)}</td></tr>
            ))}
          </Table>
        )}
      </Card>
    </div>
  );
}

const tone = (v?: number | null) => (v == null || v < 80 ? "primary" : v < 92 ? "warn" : "bad");
export const rate = (v: number | null) => (v == null ? "–" : `${fmtBytes(v)}/s`);

function Meter({ icon: Icon, label, value, detail }: { icon: LucideIcon; label: string; value?: number | null; detail: string }) {
  return (
    <Card>
      <div className="flex items-center gap-2 text-[13px] text-muted"><Icon className="size-4 text-accent" />{label}</div>
      <div className="mt-2 font-display text-[30px] leading-none font-semibold tabular-nums">{percent(value)}</div>
      <Progress value={value ?? 0} tone={tone(value)} className="mt-3.5" />
      <div className="mt-2 truncate text-[12.5px] text-subtle">{detail}</div>
    </Card>
  );
}

function Chart({ points }: { points: Point[] }) {
  const path = (key: keyof Point) => {
    let pen = "M";
    return points.map((p, i) => {
      const v = p[key];
      if (v == null) { pen = "M"; return ""; }
      const step = `${pen}${((POINTS - points.length + i) / (POINTS - 1)) * 600},${200 - v * 2}`;
      pen = "L";
      return step;
    }).join("");
  };
  return (
    <div>
      <div className="flex gap-2.5">
        <div className="flex h-44 flex-col justify-between text-right text-[11px] leading-none text-subtle tabular-nums"><span>100%</span><span>50%</span><span>0%</span></div>
        <svg viewBox="0 0 600 200" preserveAspectRatio="none" className="h-44 min-w-0 flex-1 overflow-visible" role="img" aria-label="Uso de procesador y memoria durante el último minuto">
          {[0, 50, 100, 150, 200].map(y => <line key={y} x1="0" x2="600" y1={y} y2={y} stroke="var(--color-line)" vectorEffect="non-scaling-stroke" />)}
          <path d={path("ram")} fill="none" stroke="var(--color-ok)" strokeWidth="2" strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
          <path d={path("cpu")} fill="none" stroke="var(--color-primary-hover)" strokeWidth="2" strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
        </svg>
      </div>
      <div className="mt-3 flex gap-4 text-[12px] text-muted">
        <span className="flex items-center gap-1.5"><i className="h-0.5 w-3.5 rounded bg-primary-hover" />Procesador</span>
        <span className="flex items-center gap-1.5"><i className="h-0.5 w-3.5 rounded bg-ok" />Memoria</span>
      </div>
    </div>
  );
}
