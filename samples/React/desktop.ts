// Extend this map with your BindAsync request and response types. Commands
// outside the map accept arbitrary inputs and return unknown.
export interface FrameCommands {}

// Map host event names to their JSON payloads. Unlisted events receive unknown.
export interface FrameEvents {}

type Command<Name extends string> = Name extends keyof FrameCommands
  ? FrameCommands[Name]
  : { request: unknown; response: unknown };

export interface FrameInvokeOptions {
  timeoutMs?: number;
  signal?: AbortSignal;
}

const errorCodes = [
  "not_ready", "transport_unavailable", "invalid_command", "unknown_command",
  "invalid_options", "invalid_payload", "request_too_large", "response_too_large",
  "busy", "timeout", "cancelled", "handler_failed"
] as const;

export interface FrameError extends Error {
  name: "FrameError";
  code: typeof errorCodes[number];
}

export function isFrameError(error: unknown): error is FrameError {
  return error instanceof Error && error.name === "FrameError" &&
    "code" in error && errorCodes.some(code => code === error.code);
}

export interface FrameDesktop {
  readonly ready: boolean;
  on<Name extends string>(
    event: Name,
    listener: (value: Name extends keyof FrameEvents ? FrameEvents[Name] : unknown) => void
  ): () => void;
  call(command: string): Promise<string | null>;
  invoke<Name extends string>(
    command: Name,
    payload: Command<NoInfer<Name>>["request"],
    options?: FrameInvokeOptions
  ): Promise<Command<Name>["response"]>;
}

declare global {
  interface Window {
    frameDesktop?: FrameDesktop;
  }
}

// Shared by both pages. A component can mount before or after the native
// challenge. A regular browser has no bridge and leaves the controls disabled.
export function onDesktopReady(callback: () => void): () => void {
  if (window.frameDesktop?.ready) callback();
  else window.addEventListener("frame-ready", callback, { once: true });
  return () => window.removeEventListener("frame-ready", callback);
}
