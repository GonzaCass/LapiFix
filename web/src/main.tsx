import { createRoot } from "react-dom/client";
import { App } from "./App";
import { emit } from "./api";
import "./app.css";
import { receive } from "./kit/ipc";

declare global {
  interface Window {
    __lapiReceive?: typeof receive;
    __lapiEvent?: typeof emit;
  }
}
window.__lapiReceive = receive;
window.__lapiEvent = emit;
createRoot(document.getElementById("root")!).render(<App />);
