import { FolderOpen, History, Play, Printer, RefreshCw, Search, Settings2, Sparkles, Stethoscope, TerminalSquare, Wrench } from "lucide-react";
import { useRef, useState } from "react";
import { open, useApp, useEvent, type Action } from "../api";
import { confirm, toast, toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { errText } from "../kit/lib";
import { Button, Card, Empty, Input, Tag } from "../kit/ui";
import { AdminNotice, appendLog, Console, Select, Status } from "../shared";

const plain = (s: string) => s.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();

export function RepairView() {
  const { info, filter, setFilter } = useApp();
  const [running, setRunning] = useState<Action | null>(null);
  const [status, setStatus] = useState("");
  const [log, setLog] = useState("");
  const result = useRef<HTMLDivElement>(null);
  useEvent("repair", e => setLog(old => appendLog(old, e.text)));

  const query = plain(filter.trim());
  const visible = info.actions.filter(a => !query || plain(a.name).includes(query) || plain(a.category).startsWith(query));
  const categories = [...new Set(visible.map(a => a.category))];

  const run = async (action: Action) => {
    if (action.changesSystem && !(await confirm({
      title: action.name, ok: "Ejecutar",
      body: <><p>{action.description}</p><code className="selectable mt-3 block rounded-lg bg-rail p-3 font-mono text-[12px] break-words">{action.command}</code></>,
    }))) return;
    setRunning(action);
    setLog("");
    setStatus(`En curso: ${action.name}`);
    requestAnimationFrame(() => result.current?.scrollIntoView({ behavior: "smooth", block: "nearest" }));
    try { setStatus(`${action.name}: ${await invoke<string>("RunRepair", { index: action.index })}`); }
    catch (e) { setStatus(`No se pudo completar: ${errText(e)}`); toastError(e); }
    finally { setRunning(null); }
  };

  return (
    <>
      {!info.elevated && <AdminNotice page="repair">SFC, DISM y la mayoría de las reparaciones lo necesitan. Las que no, ya las podés usar.</AdminNotice>}
      <div ref={result}>
        {status && (
          <Card title="Resultado" icon={<TerminalSquare />} className="mb-4" action={<Button size="sm" icon={<FolderOpen />} onClick={() => open("logs")}>Registros</Button>}>
            <Status>{status}</Status>
            <Console text={log || (running ? "Esperando la respuesta de Windows…" : "El comando no devolvió texto.")} className="mt-3" />
          </Card>
        )}
      </div>
      <div className="relative mb-4">
        <Search className="pointer-events-none absolute top-2.5 left-3 size-4 text-subtle" />
        <Input className="pl-9" value={filter} onChange={e => setFilter(e.target.value)} placeholder="Buscar por nombre o categoría" aria-label="Buscar reparaciones" />
      </div>
      <div className="grid gap-4">
        {categories.length === 0 && <Empty>No hay operaciones que coincidan.</Empty>}
        {categories.map(category => (
          <Card key={category} title={category}>
            {visible.filter(a => a.category === category).map(action => (
              <div key={action.index} className="flex items-center justify-between gap-4 border-b py-3 first:pt-0 last:border-0 last:pb-0">
                <div className="min-w-0">
                  <div className="flex flex-wrap items-center gap-2 text-[13.5px] font-medium">
                    {action.name}
                    <Tag tone={action.changesSystem ? "accent" : "neutral"}>{action.changesSystem ? "Repara" : "Solo revisa"}</Tag>
                  </div>
                  <p className="mt-0.5 text-[12.5px] leading-snug text-muted">{action.description}</p>
                </div>
                <Button
                  size="sm" icon={action.changesSystem ? <Wrench /> : <Play />} busy={running?.index === action.index} aria-label={`${action.changesSystem ? "Ejecutar" : "Revisar"}: ${action.name}`}
                  disabled={!!running || (action.requiresAdmin && !info.elevated)} onClick={() => run(action)}
                >
                  {action.changesSystem ? "Ejecutar" : "Revisar"}
                </Button>
              </div>
            ))}
          </Card>
        ))}
        <Printers />
        <Card title="Herramientas de Windows" icon={<Settings2 />}>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" icon={<History />} onClick={() => open("restore")}>Protección del sistema</Button>
            <Button size="sm" icon={<RefreshCw />} onClick={() => open("recovery")}>Recuperación</Button>
            <Button size="sm" icon={<Stethoscope />} onClick={() => open("troubleshoot")}>Solucionadores</Button>
            <Button size="sm" icon={<Settings2 />} onClick={() => open("folders")}>Opciones del Explorador</Button>
            <Button size="sm" icon={<Sparkles />} onClick={() => invoke("RefreshIcons").then(() => toast("Windows está actualizando los iconos del Explorador.")).catch(toastError)}>Actualizar iconos</Button>
            <Button size="sm" icon={<FolderOpen />} onClick={() => open("logs")}>Registros de LapiFix</Button>
          </div>
        </Card>
      </div>
    </>
  );
}

function Printers() {
  const [list, setList] = useState<{ default: string | null; installed: string[] } | null>(null);
  const [selected, setSelected] = useState("");
  const [busy, setBusy] = useState(false);
  const load = async () => {
    setBusy(true);
    try {
      const next = await invoke<NonNullable<typeof list>>("GetPrinters");
      setList(next);
      setSelected(next.default ?? next.installed[0] ?? "");
    } catch (e) { toastError(e); } finally { setBusy(false); }
  };
  const apply = async () => {
    setBusy(true);
    try {
      await invoke("SetPrinter", { name: selected });
      setList(l => l && { ...l, default: selected });
      toast(`${selected} es ahora la impresora predeterminada.`);
    } catch (e) { toastError(e); } finally { setBusy(false); }
  };
  return (
    <Card title="Impresora predeterminada" icon={<Printer />} action={<Button size="sm" busy={busy} icon={<RefreshCw />} onClick={load}>{list ? "Actualizar" : "Ver impresoras"}</Button>}>
      {!list ? <Status>Elegí con cuál imprime Windows si no indicás otra.</Status> : list.installed.length === 0 ? <Status>No hay impresoras instaladas.</Status> : (
        <div className="flex items-center gap-2">
          <Select label="Impresora" value={selected} disabled={busy} onChange={setSelected} options={list.installed.map(name => ({ value: name, label: name === list.default ? `${name} (actual)` : name }))} />
          <Button disabled={busy || !selected || selected === list.default} onClick={apply}>Usar esta</Button>
        </div>
      )}
    </Card>
  );
}
