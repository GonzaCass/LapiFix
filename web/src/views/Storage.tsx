import { FileSearch, FolderOpen, FolderSearch, Sparkles, Trash2, X } from "lucide-react";
import { useState } from "react";
import { open, type ScanResult, type StorageMode } from "../api";
import { toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { errText, fmtBytes, num, plural } from "../kit/lib";
import { Button, Card, Empty, Field, Loading, Table, Tabs, Tag } from "../kit/ui";
import { Select, Status } from "../shared";

const MB = 1_048_576;
const MODES: Record<StorageMode, { label: string; detail: string }> = {
  large: { label: "Grandes", detail: "Los 100 archivos que más ocupan dentro de la carpeta." },
  old: { label: "Viejos", detail: "Archivos que no se modifican hace más de 90 días." },
  duplicate: { label: "Repetidos", detail: "Copias con el mismo contenido, comparado con SHA-256." },
};

export function StorageView() {
  const [mode, setMode] = useState<StorageMode>("large");
  const [minimum, setMinimum] = useState(100 * MB);
  const [folder, setFolder] = useState("");
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<ScanResult | null>(null);
  const [error, setError] = useState("");

  const change = (next: StorageMode) => {
    setMode(next);
    setResult(null);
    if (next === "duplicate") setMinimum(MB);
  };
  const scan = async () => {
    try {
      const path = await invoke<string | null>("PickFolder", { downloads: mode === "old" });
      if (!path) return;
      setFolder(path);
      setBusy(true);
      setResult(null);
      setError("");
      setResult(await invoke<ScanResult>("Scan", { folder: path, mode, minimum }));
    } catch (e) { setError(errText(e)); } finally { setBusy(false); }
  };

  return (
    <div className="grid gap-4">
      <Card>
        <div className="flex flex-wrap items-end gap-3">
          <div className={busy ? "pointer-events-none opacity-50" : ""}>
            <Tabs value={mode} onChange={change} options={(Object.keys(MODES) as StorageMode[]).map(value => ({ value, label: MODES[value].label }))} />
          </div>
          {mode !== "old" && (
            <Field label="Tamaño mínimo">
              <Select label="Tamaño mínimo" value={minimum} disabled={busy} onChange={v => setMinimum(Number(v))} options={[1, 10, 100, 500, 1024].map(m => ({ value: m * MB, label: m === 1024 ? "1 GB" : `${m} MB` }))} />
            </Field>
          )}
          <div className="ml-auto flex gap-2">
            {busy && <Button icon={<X />} onClick={() => invoke("CancelScan").catch(toastError)}>Cancelar</Button>}
            <Button variant="primary" busy={busy} icon={<FolderSearch />} onClick={scan}>Elegir carpeta y buscar</Button>
          </div>
        </div>
        <p className="mt-3 text-[12.5px] text-muted">{MODES[mode].detail} LapiFix no borra nada: vos decidís qué hacer con cada archivo.</p>
      </Card>
      <Card title={folder ? <span className="truncate" title={folder}>{folder}</span> : "Resultados"} icon={<FileSearch />}>
        {busy ? <Loading>Revisando la carpeta…</Loading> : error ? <Status>{error}</Status> : !result ? <Empty>Elegí una carpeta para empezar.</Empty> : (
          <>
            <Status>
              {plural(result.matched, "coincidencia", "coincidencias")} en {plural(result.inspected, "archivo revisado", "archivos revisados")}
              {result.matched > result.files.length && `. Se muestran ${num(result.files.length)}`}.
            </Status>
            {result.files.length > 0 && (
              <div className="mt-3">
                <Table head={["Archivo", "Modificado", "Tamaño", ""]}>
                  {result.files.map(f => (
                    <tr key={f.path}>
                      <td className="max-w-0 w-full">
                        <div className="flex items-center gap-2"><span className="truncate font-medium">{f.name}</span>{f.group > 0 && <Tag tone="accent">Grupo {f.group}</Tag>}</div>
                        <div className="selectable truncate text-[12px] text-subtle" title={f.path}>{f.path}</div>
                      </td>
                      <td className="whitespace-nowrap text-muted">{new Date(f.modified).toLocaleDateString("es-AR")}</td>
                      <td className="whitespace-nowrap tabular-nums">{fmtBytes(f.size)}</td>
                      <td><Button size="sm" variant="ghost" icon={<FolderOpen />} aria-label={`Mostrar ${f.name} en su carpeta`} onClick={() => invoke("Reveal", { path: f.path }).catch(toastError)}>Mostrar</Button></td>
                    </tr>
                  ))}
                </Table>
              </div>
            )}
          </>
        )}
      </Card>
      <div className="flex flex-wrap gap-2">
        <Button size="sm" icon={<Trash2 />} onClick={() => open("recycle")}>Papelera de reciclaje</Button>
        <Button size="sm" icon={<Sparkles />} onClick={() => open("cleanup")}>Limpieza recomendada por Windows</Button>
      </div>
    </div>
  );
}
