import { KeyRound } from "lucide-react";
import { useEffect, useRef, type ReactNode } from "react";
import { elevate, type Page } from "./api";
import { cn } from "./kit/lib";
import { Button } from "./kit/ui";

/** Salida de un comando, siempre desplazada hasta lo último. */
export function Console({ text, className }: { text: string; className?: string }) {
  const ref = useRef<HTMLPreElement>(null);
  useEffect(() => { ref.current?.scrollTo(0, ref.current.scrollHeight); }, [text]);
  return <pre ref={ref} className={cn("selectable h-56 overflow-auto rounded-lg border bg-rail p-3 font-mono text-[12px] leading-relaxed whitespace-pre-wrap text-muted", className)}>{text}</pre>;
}

export const appendLog = (old: string, text: string) => (old.length > 100_000 ? old.slice(-70_000) : old) + text;

export function AdminNotice({ page, children }: { page: Page; children: ReactNode }) {
  return (
    <div className="mb-4 flex items-center gap-4 rounded-xl border border-warn/30 bg-warn/6 px-4 py-3">
      <div className="min-w-0 flex-1 text-[13px]">
        <strong className="font-semibold">Falta el permiso de administrador</strong>
        <p className="mt-0.5 text-muted">{children}</p>
      </div>
      <Button variant="warn" size="sm" icon={<KeyRound />} onClick={() => elevate(page)}>Reiniciar como admin</Button>
    </div>
  );
}

export const Status = ({ children }: { children: ReactNode }) => <p role="status" className="selectable text-[13px] text-muted">{children}</p>;

export function Select<T extends string | number>({ value, onChange, options, disabled, label }: { value: T; onChange: (v: string) => void; options: { value: T; label: string }[]; disabled?: boolean; label: string }) {
  return (
    <select
      value={value} aria-label={label} disabled={disabled} onChange={e => onChange(e.target.value)}
      className="h-9 min-w-0 rounded-lg border border-line-strong bg-rail px-2.5 text-[13.5px] text-fg outline-none focus:border-primary/60 focus:ring-3 focus:ring-primary/20 disabled:opacity-45 [&_option]:bg-raised"
    >
      {options.map(o => <option key={o.value} value={o.value}>{o.label}</option>)}
    </select>
  );
}
