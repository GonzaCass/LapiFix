import { Activity, Download, ExternalLink, FileChartColumn, FolderOpen, Play, Save, Square } from "lucide-react";
import { useState } from "react";
import { open, percent, useApp, useEvent, type Report } from "../api";
import { toast, toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { cn, dec, errText, num, plural } from "../kit/lib";
import { Button, Card, Empty, Field, Input } from "../kit/ui";
import { AdminNotice, appendLog, Console, Status } from "../shared";

export function CaptureView() {
  const { info } = useApp();
  const [target, setTarget] = useState("");
  const [state, setState] = useState<"off" | "starting" | "on" | "stopping">("off");
  const [status, setStatus] = useState("Iniciá la captura, reproducí el tirón y detenela. Se corta sola a los 100 eventos.");
  const [log, setLog] = useState("");
  const [report, setReport] = useState<Report | null>(null);
  const [importing, setImporting] = useState(false);
  useEvent("capture", e => setLog(old => appendLog(old, e.text)));
  useEvent("captureStarted", () => { setState("on"); setStatus("Capturando. Reproducí el tirón ahora."); });

  const start = async () => {
    setState("starting");
    setLog("");
    try {
      const done = await invoke<{ code: number; report: Report | null } | null>("RunCapture", { target });
      if (!done) setStatus("Hace falta el ZIP oficial de Stuttometer v0.16.2 para capturar.");
      else {
        if (done.report) setReport(done.report);
        setStatus(`${done.code === 0 ? "Captura finalizada" : `El motor terminó con código ${done.code}`}${done.report ? `: ${plural(done.report.eventCount, "evento", "eventos")}` : ""}.`);
      }
    } catch (e) { setStatus(errText(e)); toastError(e); } finally { setState("off"); }
  };
  const stop = () => { setState("stopping"); invoke("StopCapture").catch(e => { toastError(e); setState(s => (s === "stopping" ? "on" : s)); }); };
  const load = async () => {
    setImporting(true);
    try { const next = await invoke<Report | null>("ImportReport"); if (next) setReport(next); } catch (e) { toastError(e); } finally { setImporting(false); }
  };
  const save = () => { invoke<string | null>("SaveReport").then(name => name && toast(`Copia guardada: ${name}`)).catch(toastError); };
  const launch = () => { invoke<boolean>("LaunchEngine").then(ok => ok && toast("Stuttometer abierto.")).catch(toastError); };

  return (
    <>
      {!info.elevated && <AdminNotice page="capture">Windows lo pide para registrar qué pasa en el equipo durante un tirón. Abrir informes no lo necesita.</AdminNotice>}
      <div className="grid gap-4">
        <Card title="Captura en vivo" icon={<Activity />} action={<Button size="sm" variant="ghost" icon={<FolderOpen />} onClick={() => open("captures")}>Capturas guardadas</Button>}>
          <div className="flex flex-wrap items-end gap-3">
            <div className="w-64"><Field label="Programa a vigilar (opcional)"><Input value={target} disabled={state !== "off"} onChange={e => setTarget(e.target.value)} placeholder="juego.exe" /></Field></div>
            {state === "off" || state === "starting"
              ? <Button variant="primary" icon={<Play />} busy={state === "starting"} disabled={!info.elevated || !info.canCapture} onClick={start}>Iniciar captura</Button>
              : <Button icon={<Square />} busy={state === "stopping"} onClick={stop}>Detener</Button>}
          </div>
          <div className="mt-3"><Status>{info.canCapture ? status : "La captura solo funciona en Windows x64, pero podés abrir informes."}</Status></div>
          {log && <Console text={log} className="mt-3 h-40" />}
          <div className="mt-4 flex flex-wrap items-center gap-2 border-t pt-3.5 text-[12.5px] text-muted">
            <span className="min-w-60 flex-1">El motor es <strong className="font-medium text-fg">Stuttometer v0.16.2</strong>, de otro autor. La primera vez bajá su ZIP oficial y elegilo cuando LapiFix lo pida.</span>
            <Button size="sm" icon={<Download />} onClick={() => open("engine")}>Bajar el motor</Button>
            <Button size="sm" icon={<ExternalLink />} disabled={!info.canCapture || state !== "off"} onClick={launch}>Abrir Stuttometer</Button>
          </div>
        </Card>
        <Card title="Informe" icon={<FileChartColumn />} action={
          <div className="flex gap-2">
            {report && <Button size="sm" variant="ghost" icon={<Save />} onClick={save}>Guardar copia</Button>}
            <Button size="sm" busy={importing} icon={<FolderOpen />} onClick={load}>Abrir informe</Button>
          </div>
        }>
          {report ? <ReportDetails key={report.fileName + report.eventCount} report={report} /> : <Empty>Acá vas a ver cada tirón y su causa probable. También podés abrir un informe JSON o JSONL.</Empty>}
        </Card>
      </div>
    </>
  );
}

function ReportDetails({ report }: { report: Report }) {
  const [selected, setSelected] = useState(0);
  const s = report.summary;
  const facts = [
    s?.durationMs && ["Duración", `${dec(s.durationMs / 1000)} s`], s?.frames && ["Fotogramas", num(s.frames)], s?.fps && ["FPS medios", dec(s.fps)],
    s?.lowFps && ["1% más bajo", `${dec(s.lowFps)} FPS`], s?.p99 && ["P99", `${dec(s.p99)} ms`],
  ].filter(Boolean) as [string, string][];
  const event = report.events[selected];
  return (
    <>
      <Status>{report.fileName} · {plural(report.eventCount, "evento", "eventos")}{report.eventCount > report.events.length && `, últimos ${report.events.length} visibles`}</Status>
      {facts.length > 0 && (
        <dl className="mt-3 flex flex-wrap gap-x-8 gap-y-3 rounded-lg bg-rail px-4 py-3">
          {facts.map(([k, v]) => <div key={k}><dt className="text-[12px] text-subtle">{k}</dt><dd className="text-[16px] font-semibold tabular-nums">{v}</dd></div>)}
        </dl>
      )}
      {event ? (
        <div className="mt-3 grid grid-cols-[minmax(0,1fr)_minmax(0,1.4fr)] gap-4">
          <div className="grid max-h-96 content-start gap-0.5 overflow-y-auto">
            {report.events.map((e, i) => (
              <button key={i} type="button" aria-pressed={i === selected} onClick={() => setSelected(i)} className={cn("rounded-lg px-3 py-2 text-left text-[13px] hover:bg-hover", i === selected && "bg-primary/14 hover:bg-primary/18")}>
                <div className="flex justify-between gap-2"><span className="truncate font-medium">{e.source}</span><span className="shrink-0 text-subtle tabular-nums">{e.when && new Date(e.when).toLocaleTimeString("es-AR")}</span></div>
                <div className="truncate text-[12px] text-muted">{[e.process, e.duration ? `${dec(e.duration)} ms` : ""].filter(Boolean).join(" · ") || "Todo el equipo"}</div>
              </button>
            ))}
          </div>
          <div className="selectable grid content-start gap-3 rounded-lg bg-rail p-4 text-[13px]">
            <div>
              <div className="text-[14.5px] font-semibold">{event.source}</div>
              <div className="text-muted">{[event.process, event.duration ? `${dec(event.duration, 2)} ms` : "", event.glitches ? plural(event.glitches, "interrupción", "interrupciones") : ""].filter(Boolean).join(" · ")}</div>
            </div>
            <div className="font-medium">{event.causes.length ? "Causas probables" : "El informe no propone causas."}</div>
            {event.causes.map((c, i) => (
              <div key={i} className="border-t pt-3">
                <div className="flex justify-between gap-3 font-medium"><span>{c.hypothesis}</span>{c.confidence != null && <span className="shrink-0 text-accent">{percent(c.confidence * 100)}</span>}</div>
                {c.summary && <p className="mt-0.5 text-muted">{c.summary}</p>}
              </div>
            ))}
          </div>
        </div>
      ) : <Empty>No se registraron tirones.</Empty>}
    </>
  );
}
