import { CircleAlert, CircleCheck, ExternalLink, Gauge, HardDriveDownload, Info, Lightbulb, MonitorCog, ScanSearch, Undo2, X, type LucideIcon } from "lucide-react";
import { useState, type ReactNode } from "react";
import { open, useApp, type Finding, type FindingStatus, type GpuProgram, type Optimization } from "../api";
import { confirm, toast, toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { cn, errText, fmtBytes, plural } from "../kit/lib";
import { Button, Card, Empty, Loading, Switch, Table, Tag, type Tone } from "../kit/ui";
import { AdminNotice, Status } from "../shared";
import { rate } from "./Home";

const STATUS: Record<FindingStatus, { icon: LucideIcon; color: string }> = {
  warn: { icon: CircleAlert, color: "text-warn" },
  suggest: { icon: Lightbulb, color: "text-accent" },
  info: { icon: Info, color: "text-subtle" },
  ok: { icon: CircleCheck, color: "text-ok" },
};
const QUICK = 15;
const LONG = 60;

export function OptimizeView() {
  const { info } = useApp();
  const [result, setResult] = useState<Optimization | null>(null);
  const [scanning, setScanning] = useState(0);
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");

  const scan = async (seconds: number) => {
    setScanning(seconds);
    setError("");
    try { setResult(await invoke<Optimization>("Optimize", { seconds })); }
    catch (e) { setError(errText(e)); }
    finally { setScanning(0); }
  };
  const mark = (id: string, change: Partial<Finding>) => setResult(r => r && { ...r, findings: r.findings.map(f => (f.id === id ? { ...f, ...change } : f)) });

  const apply = async (finding: Finding) => {
    const fix = finding.fix!;
    if (!(await confirm({
      title: `${fix.label}: ${finding.title}`, ok: "Aplicar",
      body: (
        <>
          <p>{fix.explain}{fix.restart && " Se aplica al reiniciar Windows."} Después lo podés deshacer desde acá.</p>
          <code className="selectable mt-3 block rounded-lg bg-rail p-3 font-mono text-[12px] break-words">{fix.change}</code>
        </>
      ),
    }))) return;
    setBusy(finding.id);
    try {
      await invoke("ApplyFix", { id: fix.id });
      mark(finding.id, { undo: true });
      // El tope era del plan anterior: con el nuevo ya no corre.
      if (fix.id === "plan") setResult(r => r && { ...r, findings: r.findings.filter(f => f.id !== "cpuLimit" || f.undo) });
      toast(fix.restart ? "Listo. Reiniciá Windows para que tome el cambio." : "Listo, cambio aplicado.");
    } catch (e) { toastError(e); } finally { setBusy(""); }
  };
  const undo = async (finding: Finding) => {
    setBusy(finding.id);
    try {
      await invoke("UndoFix", { id: finding.id });
      mark(finding.id, { undo: false });
      toast("Volvió a como estaba antes. Analizá de nuevo para ver el estado actual.");
    } catch (e) { toastError(e); } finally { setBusy(""); }
  };
  const setGpu = async (program: GpuProgram, dedicated: boolean) => {
    try {
      await invoke("SetProgramGpu", { path: program.path, dedicated });
      setResult(r => r && { ...r, programs: r.programs.map(p => (p.path === program.path ? { ...p, preferred: dedicated } : p)) });
      toast(`Cerrá y volvé a abrir ${program.name} para que tome el cambio.`);
    } catch (e) { toastError(e); }
  };

  const pending = result?.findings.filter(f => f.undo || f.status === "warn" || f.status === "suggest") ?? [];
  const order: FindingStatus[] = ["warn", "suggest", "info", "ok"];
  pending.sort((a, b) => order.indexOf(a.status) - order.indexOf(b.status));
  const rest = result?.findings.filter(f => !pending.includes(f)) ?? [];
  const count = pending.filter(f => !f.undo).length;
  const row = (finding: Finding) => <Row key={finding.id} finding={finding} busy={busy === finding.id} locked={!!busy || !!scanning} elevated={info.elevated} onApply={apply} onUndo={undo} />;

  return (
    <div className="grid gap-4">
      {!info.elevated && <div className="-mb-4"><AdminNotice page="optimize">El análisis funciona igual. Sin el permiso no se puede leer el desgaste del SSD ni aplicar los cambios que afectan a todo Windows.</AdminNotice></div>}
      <Card>
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="min-w-0 flex-1">
            <h2 className="font-display text-[17px] font-semibold">{!result ? "Revisá tu equipo" : count ? plural(count, "cosa para mejorar", "cosas para mejorar") : "No encontramos nada para mejorar"}</h2>
            <p className="mt-1 text-[13px] text-muted">Mira el disco, la memoria, la energía, la placa de video y sus drivers. Analizar no cambia nada: cada ajuste lo elegís vos.</p>
          </div>
          <div className="flex gap-2">
            {scanning > 0 && <Button icon={<X />} onClick={() => invoke("CancelOptimize").catch(toastError)}>Cancelar</Button>}
            <Button variant="primary" busy={scanning > 0} icon={<ScanSearch />} onClick={() => scan(QUICK)}>{result ? "Analizar de nuevo" : "Analizar"}</Button>
          </div>
        </div>
        {scanning > 0 && <Loading>Midiendo cuánto se escribe en el disco durante {scanning} segundos…</Loading>}
        {error && <div className="mt-3"><Status>{error}</Status></div>}
      </Card>

      {result && (
        <>
          {pending.length > 0 && <Card title="Para mejorar" icon={<Gauge />}>{pending.map(row)}</Card>}

          <Card title="Escrituras en el disco" icon={<HardDriveDownload />} action={<Button size="sm" disabled={scanning > 0} onClick={() => scan(LONG)}>Medir un minuto</Button>}>
            <p className="mb-3 text-[12.5px] text-muted">Dejá la PC en reposo y medí un minuto: si algún programa sigue escribiendo mucho, está gastando el SSD sin necesidad.</p>
            <div className="mb-3 grid grid-cols-[repeat(auto-fit,minmax(15rem,1fr))] gap-2.5">
              {result.disks.map(d => (
                <div key={d.number} className="rounded-lg border bg-rail px-3 py-2.5 text-[12.5px]">
                  <div className="flex items-center gap-2"><span className="truncate font-medium" title={d.name}>{d.name}</span>{d.ssd !== null && <Tag>{d.ssd ? "SSD" : "Mecánico"}</Tag>}{d.system && <Tag tone="accent">Sistema</Tag>}</div>
                  <div className="mt-1 text-muted tabular-nums">{rate(d.rate)} ahora · {fmtBytes(d.sinceBoot)} desde que prendiste la PC</div>
                </div>
              ))}
            </div>
            {result.writers.length === 0 ? <Empty>Ningún programa escribió durante la medición.</Empty> : (
              <Table head={["Programa", `Escribió en ${Math.round(result.seconds)} s`, "Si siguiera así"]}>
                {result.writers.map(w => (
                  <tr key={w.name} className="tabular-nums"><td className="font-medium">{w.name}</td><td>{fmtBytes(w.bytes)}</td><td className={cn(result.seconds >= LONG - 5 && w.rate * 86400 > 50 * 1024 ** 3 && "text-warn")}>{fmtBytes(w.rate * 86400)} por día</td></tr>
                ))}
              </Table>
            )}
          </Card>

          <Card title="Placas de video" icon={<MonitorCog />}>
            <div className="grid gap-2">
              {result.gpus.map((g, i) => (
                <div key={i} className="flex flex-wrap items-center gap-2 text-[13px]">
                  <span className="font-medium">{g.name}</span><Tag tone={g.dedicated ? "accent" : "neutral"}>{g.dedicated ? "Dedicada" : "Integrada"}</Tag>
                  <span className="text-[12.5px] text-muted">{[g.driver && `driver ${g.driver}`, !result.remote && (g.displays ? plural(g.displays, "monitor", "monitores") : "sin monitores")].filter(Boolean).join(" · ")}</span>
                </div>
              ))}
            </div>
            {result.programs.length > 0 && (
              <div className="mt-4 border-t pt-3">
                <p className="mb-1 text-[12.5px] text-muted">Programas que usan la placa integrada o que Windows tiene configurados para usarla. Activá los que quieras pasar a la dedicada: en una notebook gastan más batería.</p>
                {result.programs.map(p => (
                  <div key={p.path} className="flex items-center justify-between gap-4 border-b py-2.5 last:border-0 last:pb-0">
                    <div className="min-w-0"><div className="text-[13px] font-medium">{p.name}{p.memory > 0 && <span className="ml-2 font-normal text-subtle">{fmtBytes(p.memory)} de video</span>}</div><div className="selectable truncate text-[12px] text-subtle" title={p.path}>{p.path}</div></div>
                    {p.canChange ? <Switch checked={p.preferred} label={`Usar la placa dedicada para ${p.name}`} onChange={v => setGpu(p, v)} /> : <Button size="sm" variant="ghost" icon={<ExternalLink />} onClick={() => open("graphics")}>Cambiar en Windows</Button>}
                  </div>
                ))}
              </div>
            )}
          </Card>

          <Card title="El resto" icon={<CircleCheck />}>{rest.map(row)}</Card>
        </>
      )}
    </div>
  );
}

function Row({ finding: f, busy, locked, elevated, onApply, onUndo }: { finding: Finding; busy: boolean; locked: boolean; elevated: boolean; onApply: (f: Finding) => void; onUndo: (f: Finding) => void }) {
  const { icon: Icon, color } = STATUS[f.undo ? "ok" : f.status];
  const tone: Tone = f.status === "warn" ? "warn" : "neutral";
  let action: ReactNode = null;
  const blocked = !elevated && ["fastStartup", "trim", "pageFile"].includes(f.id);
  if (f.undo) action = <Button size="sm" icon={<Undo2 />} busy={busy} disabled={locked || blocked} onClick={() => onUndo(f)}>Deshacer</Button>;
  else if (f.fix && f.status !== "info") action = <Button size="sm" variant={f.status === "warn" ? "primary" : "outline"} busy={busy} disabled={locked || blocked} title={blocked ? "Necesita permisos de administrador" : undefined} onClick={() => onApply(f)}>{f.fix.label}</Button>;
  else if (f.link) action = <Button size="sm" variant="ghost" icon={<ExternalLink />} onClick={() => open(f.link!.target)}>{f.link.label}</Button>;
  return (
    <div className="flex items-start gap-3 border-b py-3 first:pt-0 last:border-0 last:pb-0">
      <Icon className={cn("mt-0.5 size-4 shrink-0", color)} />
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-center gap-2 text-[13.5px] font-medium">{f.title}{f.value && <Tag tone={tone}>{f.value}</Tag>}{f.undo && <Tag tone="ok">Lo cambiaste con LapiFix</Tag>}</div>
        <p className="selectable mt-0.5 text-[12.5px] leading-snug text-muted">{f.detail}</p>
      </div>
      {action}
    </div>
  );
}
