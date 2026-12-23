import { Network, Play, Plug, Square, Upload } from "lucide-react";
import { useEffect, useState } from "react";
import { open, useApp, useEvent, type TrafficRow } from "../api";
import { confirm, toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { errText, fmtBytes } from "../kit/lib";
import { Button, Card, Empty, Input, Loading, Table, Tag } from "../kit/ui";
import { AdminNotice, Status } from "../shared";
import { rate } from "./Home";

export function NetworkView() {
  const { info } = useApp();
  return (
    <>
      {!info.elevated && <AdminNotice page="network">Windows lo pide para medir el tráfico de cada programa y para limitar la subida.</AdminNotice>}
      <div className="grid gap-4">
        <Connection />
        <Traffic />
        <UploadLimit />
      </div>
    </>
  );
}

function Connection() {
  const [result, setResult] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const check = async () => {
    setBusy(true);
    try { setResult(await invoke<string[]>("CheckConnection")); } catch (e) { toastError(e); } finally { setBusy(false); }
  };
  return (
    <Card title="Probar la conexión" icon={<Plug />} action={
      <div className="flex gap-2"><Button size="sm" variant="ghost" onClick={() => open("network")}>Ajustes de red</Button><Button size="sm" busy={busy} icon={<Play />} onClick={check}>Probar</Button></div>
    }>
      <Status>{result.length ? result.map(line => <span key={line} className="block">{line}</span>) : "Comprueba si responde el router y si se resuelven los nombres de los sitios."}</Status>
    </Card>
  );
}

function Traffic() {
  const { info, page } = useApp();
  const [state, setState] = useState<"off" | "starting" | "on" | "stopping">("off");
  const [rows, setRows] = useState<TrafficRow[]>([]);
  const [status, setStatus] = useState("Iniciá la medición para ver velocidades y totales de esta sesión.");
  useEvent("traffic", () => { setState("on"); setStatus("Midiendo TCP y UDP de cada programa."); });
  useEffect(() => {
    if (state !== "on" || page !== "network") return;
    const timer = setInterval(() => invoke<TrafficRow[] | null>("GetTraffic").then(next => next && setRows(next)).catch(() => {}), 1000);
    return () => clearInterval(timer);
  }, [state, page]);

  const start = async () => {
    setState("starting");
    setRows([]);
    try { await invoke("RunTraffic"); setStatus("Medición detenida. Queda la última lectura."); }
    catch (e) { setStatus(`Windows no pudo medir el tráfico: ${errText(e)}`); }
    finally { setState("off"); }
  };
  const stop = () => { setState("stopping"); invoke("StopTraffic").catch(e => { toastError(e); setState("on"); }); };

  return (
    <Card title="Tráfico en vivo" icon={<Network />} action={
      state === "off" || state === "starting"
        ? <Button size="sm" variant="primary" busy={state === "starting"} icon={<Play />} disabled={!info.elevated} onClick={start}>Medir tráfico</Button>
        : <Button size="sm" busy={state === "stopping"} icon={<Square />} onClick={stop}>Detener</Button>
    }>
      <Status>{status}</Status>
      {rows.length > 0 ? (
        <div className="mt-3">
          <Table head={["Programa", "PID", "Bajada", "Subida", "Recibido", "Enviado"]}>
            {rows.map(r => (
              <tr key={r.pid} className="tabular-nums"><td className="font-medium">{r.name}</td><td className="text-subtle">{r.pid}</td><td>{rate(r.downRate)}</td><td>{rate(r.upRate)}</td><td className="text-muted">{fmtBytes(r.totalDown)}</td><td className="text-muted">{fmtBytes(r.totalUp)}</td></tr>
            ))}
          </Table>
        </div>
      ) : state === "on" ? <Loading>Esperando tráfico…</Loading> : <Empty>Sin lecturas todavía.</Empty>}
    </Card>
  );
}

function UploadLimit() {
  const { info } = useApp();
  const [app, setApp] = useState<string | null>(null);
  const [mbps, setMbps] = useState("5");
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState("");
  const value = Number(mbps);
  const valid = Number.isInteger(value) && value >= 1 && value <= 1000;

  const change = async (limit: number) => {
    if (!(await confirm({ title: limit ? `Limitar la subida a ${limit} Mb/s` : "Quitar el límite de subida", ok: limit ? "Limitar" : "Quitar", body: <span className="break-all">{app}</span> }))) return;
    setBusy(true);
    try { setStatus(await invoke<string>("SetLimit", { mbps: limit })); } catch (e) { setStatus(errText(e)); } finally { setBusy(false); }
  };
  return (
    <Card title={<>Limitar la subida de un programa<Tag>Hasta reiniciar</Tag></>} icon={<Upload />}>
      <div className="flex flex-wrap items-center gap-2">
        <Button disabled={busy} onClick={() => invoke<string | null>("PickLimitApp").then(setApp).catch(toastError)}>Elegir programa</Button>
        <span className="min-w-40 flex-1 truncate text-[13px] text-muted" title={app ?? ""}>{app ?? "Ninguno elegido"}</span>
        <Input className="w-20 text-right" inputMode="numeric" value={mbps} onChange={e => setMbps(e.target.value)} aria-label="Límite en megabits por segundo" aria-invalid={!valid} />
        <span className="text-[13px] text-muted">Mb/s</span>
        <Button variant="primary" busy={busy} disabled={!app || !valid || !info.elevated} onClick={() => change(value)}>Aplicar</Button>
        <Button disabled={!app || busy || !info.elevated} onClick={() => change(0)}>Quitar</Button>
      </div>
      <div className="mt-3"><Status>{status || (valid ? "Útil para que una copia en la nube no te deje sin internet. No limita la bajada." : "Ingresá un número entero entre 1 y 1000.")}</Status></div>
    </Card>
  );
}
