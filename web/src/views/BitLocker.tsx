import { ExternalLink, HardDrive, KeyRound, LockOpen, Pause, Play, RefreshCw } from "lucide-react";
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { open, useApp, type DriveState, type EncryptedDrive } from "../api";
import { confirm, toast, toastError } from "../kit/feedback";
import { invoke } from "../kit/ipc";
import { errText, fmtBytes } from "../kit/lib";
import { Button, Card, Empty, Field, Input, Loading, Modal, Progress, Tag, type Tone } from "../kit/ui";
import { AdminNotice, Status } from "../shared";

const STATES: Record<DriveState, { label: string; tone: Tone; detail: string }> = {
  off: { label: "Sin cifrar", tone: "neutral", detail: "No tiene BitLocker." },
  on: { label: "Protegido", tone: "ok", detail: "Está cifrado. Para leerlo en otra PC hace falta la contraseña o la clave de recuperación." },
  suspended: { label: "Cifrado, sin protección activa", tone: "warn", detail: "Los datos siguen cifrados, pero Windows lo abre sin pedir nada." },
  encrypting: { label: "Cifrándose", tone: "accent", detail: "Windows todavía lo está cifrando." },
  decrypting: { label: "Quitando BitLocker", tone: "accent", detail: "Podés seguir usando la PC o cerrar LapiFix: Windows continúa solo, incluso después de reiniciar." },
  paused: { label: "En pausa", tone: "warn", detail: "Una parte ya está descifrada. Podés seguir cuando quieras." },
  locked: { label: "Bloqueado", tone: "warn", detail: "Hay que abrirlo con la contraseña o la clave de recuperación antes de quitar BitLocker." },
  unknown: { label: "Sin datos", tone: "neutral", detail: "Windows no informó el estado de este disco." },
};
const nameOf = (d: EncryptedDrive) => (d.label ? `${d.letter} ${d.label}` : d.letter);

export function BitLockerView() {
  const { info, page } = useApp();
  const [drives, setDrives] = useState<EncryptedDrive[] | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState("");
  const [unlocking, setUnlocking] = useState<EncryptedDrive | null>(null);
  const reading = useRef(false);
  const shown = page === "bitlocker";

  const read = useCallback(async () => {
    if (reading.current) return;
    reading.current = true;
    try { setDrives(await invoke<EncryptedDrive[]>("GetBitLocker")); setError(""); }
    catch (e) { setError(errText(e)); }
    finally { reading.current = false; }
  }, []);
  useEffect(() => { if (shown) read(); }, [shown, read]);
  const moving = !!drives?.some(d => d.state === "decrypting" || d.state === "encrypting");
  useEffect(() => {
    if (!shown || !moving) return;
    const timer = setInterval(read, 5000);
    return () => clearInterval(timer);
  }, [shown, moving, read]);

  const run = async (drive: EncryptedDrive, command: string, done: string) => {
    setBusy(drive.letter);
    try { await invoke(command, { letter: drive.letter }); toast(done); }
    catch (e) { toastError(e); }
    finally { await read(); setBusy(""); }
  };
  const remove = async (drive: EncryptedDrive) => {
    if (!(await confirm({
      title: `Quitar BitLocker de ${nameOf(drive)}`, ok: "Quitar BitLocker", danger: true,
      body: (
        <>
          <p>Tus archivos no se borran, pero dejan de estar cifrados: cualquiera que tenga el disco en la mano va a poder leerlos sin contraseña.</p>
          <ul className="mt-3 grid list-disc gap-1.5 pl-5">
            <li>Puede tardar desde minutos hasta varias horas, según el disco. Mientras tanto podés usar la PC.</li>
            <li>{drive.removable ? "No desconectes el disco hasta que termine." : "Si es una notebook, dejala enchufada."}</li>
            <li>Si la PC es del trabajo o de la escuela, consultá antes: pueden exigir el cifrado.</li>
            <li>Para volver a protegerlo hay que cifrarlo de nuevo desde Windows, con una clave nueva.</li>
          </ul>
        </>
      ),
    }))) return;
    await run(drive, "DecryptDrive", `Windows empezó a quitar BitLocker de ${drive.letter}`);
  };

  const action = (d: EncryptedDrive): ReactNode => {
    const common = { size: "sm" as const, disabled: !info.elevated || !!busy, busy: busy === d.letter, title: info.elevated ? undefined : "Necesita permisos de administrador" };
    switch (d.state) {
      case "on": case "suspended": case "encrypting": return <Button {...common} variant="dangerOutline" icon={<LockOpen />} onClick={() => remove(d)}>Quitar BitLocker</Button>;
      case "decrypting": return <Button {...common} icon={<Pause />} onClick={() => run(d, "PauseDecrypt", `${d.letter} quedó en pausa.`)}>Pausar</Button>;
      case "paused": return <Button {...common} variant="primary" icon={<Play />} onClick={() => run(d, "DecryptDrive", `Windows sigue quitando BitLocker de ${d.letter}`)}>Continuar</Button>;
      case "locked": return <Button {...common} icon={<KeyRound />} onClick={() => setUnlocking(d)}>Desbloquear</Button>;
      default: return null;
    }
  };

  return (
    <div className="grid gap-4">
      {!info.elevated && <div className="-mb-4"><AdminNotice page="bitlocker">Podés ver qué discos están cifrados. Para quitar BitLocker, Windows pide este permiso.</AdminNotice></div>}
      <Card title="Tus discos" icon={<HardDrive />} action={<Button size="sm" icon={<RefreshCw />} disabled={!!busy} onClick={read}>Actualizar</Button>}>
        {error ? <Status>{error}</Status> : !drives ? <Loading>Consultando los discos…</Loading> : drives.length === 0 ? <Empty>Windows no informó discos que se puedan cifrar.</Empty> : drives.map(d => {
          const state = STATES[d.state];
          return (
            <div key={d.letter} className="flex items-center gap-4 border-b py-3.5 first:pt-0 last:border-0 last:pb-0">
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2 text-[13.5px] font-medium">
                  {nameOf(d)}<Tag tone={state.tone}>{state.label}</Tag>{d.system && <Tag tone="accent">Windows</Tag>}{d.removable && <Tag>Extraíble</Tag>}
                  {d.total > 0 && <span className="text-[12.5px] font-normal text-subtle">{fmtBytes(d.total)}</span>}
                </div>
                <p className="mt-0.5 text-[12.5px] leading-snug text-muted">{state.detail}</p>
                {d.percent !== null && (d.state === "decrypting" || d.state === "paused" || d.state === "encrypting") && (
                  <div className="mt-2 flex items-center gap-3">
                    <Progress value={d.state === "encrypting" ? d.percent : 100 - d.percent} tone={d.state === "paused" ? "warn" : "primary"} className="flex-1" />
                    <span className="text-[12px] text-muted tabular-nums">{d.state === "encrypting" ? `${d.percent}% cifrado` : `Falta el ${d.percent}%`}</span>
                  </div>
                )}
              </div>
              {action(d)}
            </div>
          );
        })}
      </Card>
      <div className="flex flex-wrap gap-2">
        <Button size="sm" icon={<ExternalLink />} onClick={() => open("bitlocker")}>Activar o administrar en Windows</Button>
        <Button size="sm" icon={<KeyRound />} onClick={() => open("recoveryKey")}>Buscar mi clave en la cuenta Microsoft</Button>
      </div>
      <Unlock drive={unlocking} onClose={() => setUnlocking(null)} onDone={read} />
    </div>
  );
}

function Unlock({ drive, onClose, onDone }: { drive: EncryptedDrive | null; onClose: () => void; onDone: () => Promise<void> }) {
  const [key, setKey] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const close = () => { setKey(""); setError(""); onClose(); };
  const unlock = async () => {
    setBusy(true);
    setError("");
    try {
      await invoke("UnlockDrive", { letter: drive!.letter, key });
      toast(`${drive!.letter} desbloqueado. Ahora podés quitarle BitLocker.`);
      close();
      await onDone();
    } catch (e) { setError(errText(e)); } finally { setBusy(false); }
  };
  return (
    <Modal open={!!drive} onClose={close} title={`Desbloquear ${drive?.letter ?? ""}`} footer={<><Button onClick={close}>Cancelar</Button><Button variant="primary" busy={busy} disabled={!key.trim()} onClick={unlock}>Desbloquear</Button></>}>
      <form onSubmit={e => { e.preventDefault(); if (key.trim() && !busy) unlock(); }}>
        <Field label="Contraseña o clave de recuperación de 48 números"><Input type="password" autoComplete="off" autoFocus value={key} onChange={e => setKey(e.target.value)} /></Field>
      </form>
      <p className="mt-3 text-[12.5px] text-muted">LapiFix no guarda la clave. Sin ella no hay forma de abrir el disco.</p>
      {error && <p role="alert" className="mt-3 text-[13px] text-bad">{error}</p>}
    </Modal>
  );
}
