import { readFileSync } from "node:fs";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

// La versión sale de LapiFix.csproj, así no hay que cambiarla en dos lugares.
const version = /<Version>(.+)<\/Version>/.exec(readFileSync("../LapiFix.csproj", "utf8"))![1];

// Nombres fijos: LapiFix.csproj embebe estos tres archivos.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  define: { __APP_VERSION__: JSON.stringify(version) },
  build: {
    outDir: "../assets/ui",
    emptyOutDir: true,
    target: "chrome120",
    modulePreload: false,
    rollupOptions: { output: { entryFileNames: "app.js", assetFileNames: "app[extname]", codeSplitting: false } },
  },
});
