import { createContext, useContext, useEffect, useRef } from "react";
import { toastError } from "./kit/feedback";
import { invoke } from "./kit/ipc";

export type Page = "home" | "repair" | "network" | "capture" | "storage";
export type Action = {
  index: number; name: string; description: string; changesSystem: boolean; category: string;
  requiresAdmin: boolean; program: string; command: string;
};
export type Info = { machine: string; windows: string; cores: number; elevated: boolean; page: Page; canCapture: boolean; actions: Action[] };
export type Volume = { root: string; label: string; total: number; free: number; usedPercent: number; system: boolean };
export type Sample = {
  cpu: number | null; ram: number | null; usedMemory: number; totalMemory: number; download: number | null; upload: number | null;
  volumes: Volume[]; adapters: { name: string; address: string; gateway: string; dns: string }[];
  processes: { id: number; name: string; cpu: number | null; memory: number }[];
};
export type TrafficRow = { pid: number; name: string; downRate: number; upRate: number; totalDown: number; totalUp: number };
export type StorageMode = "large" | "old" | "duplicate";
export type ScanResult = { inspected: number; matched: number; files: { path: string; name: string; size: number; modified: string; group: number }[] };
export type StutterEvent = {
  source: string; process: string; when: string | null; duration: number | null; glitches: number | null;
  causes: { hypothesis: string; summary: string; confidence: number | null }[];
};
export type Report = {
  fileName: string; eventCount: number; events: StutterEvent[];
  summary: { durationMs: number | null; frames: number | null; fps: number | null; lowFps: number | null; p99: number | null } | null;
};
export type UpdateInfo = { current: string; latest: string; available: boolean; url: string | null; size: number; notes: string };

type Event =
  | { type: "repair"; text: string }
  | { type: "capture"; text: string }
  | { type: "traffic" }
  | { type: "captureStarted" }
  | { type: "update"; percent: number }
  | { type: "blocked"; page: Page; text: string };
type Kind = Event["type"];
const listeners = new Map<Kind, Set<(event: never) => void>>();

export const emit = (event: Event) => listeners.get(event.type)?.forEach(f => f(event as never));

export function useEvent<K extends Kind>(type: K, handler: (event: Extract<Event, { type: K }>) => void) {
  const latest = useRef(handler);
  latest.current = handler;
  useEffect(() => {
    const call = (event: never) => latest.current(event);
    const set = listeners.get(type) ?? new Set();
    listeners.set(type, set.add(call));
    return () => { set.delete(call); };
  }, [type]);
}

export const open = (target: string) => { invoke("Open", { target }).catch(toastError); };
export const elevate = (page: Page) => { invoke("Elevate", { page }).catch(toastError); };

export const AppContext = createContext<{ info: Info; page: Page; go: (page: Page, filter?: string) => void; filter: string; setFilter: (v: string) => void }>(null!);
export const useApp = () => useContext(AppContext);

export const percent = (v: number | null | undefined) => (v == null ? "–" : `${v.toFixed(0)}%`);
