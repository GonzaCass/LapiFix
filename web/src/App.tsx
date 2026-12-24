import { Activity, FileSearch, Gauge, KeyRound, LayoutDashboard, LockOpen, Network, RefreshCw, ShieldCheck, Wrench, type LucideIcon } from "lucide-react";
import { useCallback, useEffect, useRef, useState, type ComponentType } from "react";
import { AppContext, elevate, open, useEvent, type Info, type Page, type UpdateInfo } from "./api";
import { BrandIcon } from "./BrandIcon";
import { Feedback, toast, toastError } from "./kit/feedback";
import { invoke } from "./kit/ipc";
import { cn, errText, fmtBytes } from "./kit/lib";
import { Button, Loading, Modal, Progress, Tag } from "./kit/ui";
import { ResizeEdges, useWindowChrome, WindowControls } from "./kit/window";
import { BitLockerView } from "./views/BitLocker";
import { CaptureView } from "./views/Capture";
import { HomeView } from "./views/Home";
import { NetworkView } from "./views/Network";
import { OptimizeView } from "./views/Optimize";
import { RepairView } from "./views/Repair";
import { StorageView } from "./views/Storage";

const PAGES: Record<Page, { title: string; detail: string; icon: LucideIcon; view: ComponentType }> = {
  home: { title: "Resumen", detail: "Cómo está tu PC ahora mismo", icon: LayoutDashboard, view: HomeView },
  repair: { title: "Reparación", detail: "Comprobá Windows y elegí qué arreglar", icon: Wrench, view: RepairView },
  optimize: { title: "Optimizar", detail: "Qué se puede mejorar en este equipo", icon: Gauge, view: OptimizeView },
  storage: { title: "Almacenamiento", detail: "Archivos grandes, viejos o repetidos", icon: FileSearch, view: StorageView },
  bitlocker: { title: "BitLocker", detail: "Qué discos están cifrados y cómo quitarles la protección", icon: LockOpen, view: BitLockerView },
  network: { title: "Red por proceso", detail: "Qué programas usan tu conexión", icon: Network, view: NetworkView },
  capture: { title: "Tirones", detail: "Registrá por qué se traba un juego o el audio", icon: Activity, view: CaptureView },
};
const NAV: { label: string; pages: Page[] }[] = [
  { label: "Tu PC", pages: ["home", "optimize", "repair", "storage", "bitlocker"] },
  { label: "Diagnóstico", pages: ["network", "capture"] },
];

export function App() {
  const maximized = useWindowChrome();
  const [info, setInfo] = useState<Info | null>(null);
  const [error, setError] = useState("");
  const [page, setPage] = useState<Page>("home");
  const [filter, setFilter] = useState("");
  const scroller = useRef<HTMLDivElement>(null);

  useEffect(() => { invoke<Info>("GetInfo").then(i => { setPage(i.page); setInfo(i); }).catch(e => setError(errText(e))); }, []);
  const go = useCallback((next: Page, search?: string) => {
    setPage(next);
    if (search !== undefined) setFilter(search);
    scroller.current?.scrollTo(0, 0);
  }, []);
  useEvent("blocked", e => { go(e.page); toast(e.text, "err"); });

  return (
    <>
      <ResizeEdges maximized={maximized} />
      <div className="grid h-full grid-cols-[232px_minmax(0,1fr)] grid-rows-[minmax(0,1fr)]">
        <aside className="flex min-h-0 flex-col gap-3.5 overflow-y-auto border-r bg-rail p-3">
          <div data-drag className="flex items-center gap-3 px-1.5 pt-1.5">
            <BrandIcon className="size-8.5" />
            <div>
              <div className="font-display text-[15px] font-semibold tracking-tight">LapiFix</div>
              <div className="text-[11.5px] text-subtle">v{__APP_VERSION__}</div>
            </div>
          </div>
          <nav className="grid gap-0.5">
            {NAV.map(group => (
              <div key={group.label} className="grid gap-0.5">
                <div className="px-2.5 pt-2.5 pb-1 text-[11.5px] font-medium text-subtle">{group.label}</div>
                {group.pages.map(id => {
                  const { icon: Icon, title } = PAGES[id];
                  return (
                    <button
                      key={id} type="button" aria-current={page === id ? "page" : undefined} onClick={() => go(id)}
                      className={cn("flex h-9 items-center gap-2.5 rounded-lg px-2.5 text-left text-[13.5px] text-muted transition-colors duration-150 hover:bg-hover hover:text-fg", page === id && "bg-primary/14 font-medium text-fg hover:bg-primary/18 [&_svg]:text-accent")}
                    >
                      <Icon className="size-4 shrink-0" />{title}
                    </button>
                  );
                })}
              </div>
            ))}
          </nav>
          <div className="mt-auto grid gap-2 pt-2">
            {info && <div className="px-1.5 text-[11.5px] leading-snug text-subtle"><div className="truncate text-muted" title={info.machine}>{info.machine}</div>{info.windows}</div>}
            <Updater />
            {info && (info.elevated
              ? <Tag tone="ok" className="justify-center py-1.5"><ShieldCheck />Administrador</Tag>
              : <Button size="sm" className="w-full" icon={<KeyRound />} onClick={() => elevate(page)}>Abrir como administrador</Button>)}
          </div>
        </aside>

        <main className="flex min-w-0 flex-col">
          <header data-drag className="flex h-14 shrink-0 items-center justify-between gap-4 border-b pr-2.5 pl-6">
            <div className="flex min-w-0 items-baseline gap-2.5">
              <h1 className="shrink-0 text-[17px] font-semibold">{PAGES[page].title}</h1>
              <span className="truncate text-[13px] text-subtle">{PAGES[page].detail}</span>
            </div>
            <WindowControls maximized={maximized} />
          </header>
          <div ref={scroller} className="min-h-0 flex-1 overflow-y-auto px-6 pt-5 pb-10">
            <div className="mx-auto max-w-6xl">
              {error && <p className="text-bad">{error}</p>}
              {!info && !error && <Loading />}
              {info && (
                <AppContext value={{ info, page, go, filter, setFilter }}>
                  {(Object.keys(PAGES) as Page[]).map(id => {
                    const View = PAGES[id].view;
                    return <div key={id} hidden={id !== page} className="animate-enter"><View /></div>;
                  })}
                </AppContext>
              )}
            </div>
          </div>
        </main>
      </div>
      <Feedback />
    </>
  );
}

function Updater() {
  const [update, setUpdate] = useState<UpdateInfo | null>(null);
  const [busy, setBusy] = useState(false);
  const [shown, setShown] = useState(false);
  const [progress, setProgress] = useState<number | null>(null);
  useEvent("update", e => setProgress(e.percent));
  const check = useCallback(async (silent: boolean) => {
    setBusy(true);
    try {
      const next = await invoke<UpdateInfo>("CheckForUpdates");
      setUpdate(next);
      if (next.available) { if (silent) toast(`Hay una versión nueva: ${next.latest}.`); else setShown(true); }
      else if (!silent) toast(`Ya tenés la última versión (${next.current}).`);
    } catch (e) { if (!silent) toastError(e); } finally { setBusy(false); }
  }, []);
  useEffect(() => { const t = setTimeout(() => check(true), 2500); return () => clearTimeout(t); }, [check]);

  const install = async () => {
    if (!update?.url) return open("releases");
    setBusy(true);
    setProgress(0);
    try {
      await invoke("InstallUpdate", { url: update.url, size: update.size });
      toast("Instalando la actualización. LapiFix se va a reabrir solo.");
    } catch (e) { toastError(e); setProgress(null); } finally { setBusy(false); }
  };
  return (
    <>
      <Button size="sm" busy={busy} icon={<RefreshCw />} variant={update?.available ? "primary" : "outline"} className="w-full" onClick={() => (update?.available ? setShown(true) : check(false))}>
        {update?.available ? `Actualizar a ${update.latest}` : update ? "Estás al día" : "Buscar actualización"}
      </Button>
      <Modal
        open={shown} onClose={() => setShown(false)} title={`LapiFix ${update?.latest ?? ""}`}
        footer={<><Button onClick={() => setShown(false)}>Más tarde</Button><Button variant="primary" busy={busy} onClick={install}>{update?.url ? "Descargar e instalar" : "Abrir página de descarga"}</Button></>}
      >
        <p className="mb-3 text-[13px] text-muted">Tenés la {update?.current}{update?.size ? `. La descarga pesa ${fmtBytes(update.size)}` : ""}.</p>
        {progress !== null && <Progress value={progress} className="mb-3" />}
        <pre className="selectable max-h-72 overflow-y-auto rounded-lg bg-rail p-3.5 font-sans text-[13px] leading-relaxed whitespace-pre-wrap">{update?.notes || "Hay una versión nueva en GitHub."}</pre>
      </Modal>
    </>
  );
}
