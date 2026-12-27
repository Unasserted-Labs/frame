import { createServer } from "vite";

// The desktop host passes its own Kestrel origin. With no argument this is
// just a browser preview. Only Kestrel serves the real FRAME client.
const desktop = process.argv[2];
const server = await createServer({
  logLevel: desktop ? "error" : "info",
  server: {
    host: "127.0.0.1", port: 5173, strictPort: true,
    cors: desktop ? { origin: desktop } : false
  },
  plugins: [{
    name: "browser-preview",
    transformIndexHtml: {
      order: "pre",
      handler: html => html.replace('<script src="/frame.js" vite-ignore></script>', "")
    }
  }]
});
await server.listen();

if (desktop) {
  // EOF also stops Vite if the desktop process is killed.
  process.stdin.on("end", () => server.close()).resume();
  console.log("FRAME_VITE_READY");
} else {
  server.printUrls();
}
