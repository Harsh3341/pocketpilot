import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import fs from 'node:fs';
import { spawn } from 'node:child_process';
import { EventEmitter } from 'node:events';

interface PendingCall {
  resolve: (value: unknown) => void;
  reject: (err: Error) => void;
}

/**
 * Connects Electron's main process to the local .NET PocketPilot runtime
 * over Windows Named Pipes or Unix Domain Sockets using NDJSON JSON-RPC 2.0.
 * If the runtime is not running, launches it as a detached background process
 * so closing the IDE window never stops running agents or messaging adapters.
 */
export class RuntimeBridge extends EventEmitter {
  private socket: net.Socket | null = null;
  private buffer = '';
  private nextId = 1;
  private pending = new Map<number, PendingCall>();
  private connected = false;
  private connecting = false;
  private reconnectTimer: NodeJS.Timeout | null = null;
  private disposed = false;
  private readonly endpoint: string;

  constructor(endpoint?: string) {
    super();
    this.endpoint = endpoint ?? RuntimeBridge.defaultEndpoint();
  }

  static defaultEndpoint(): string {
    if (process.env.POCKETPILOT_IPC_ENDPOINT) {
      const custom = process.env.POCKETPILOT_IPC_ENDPOINT;
      if (process.platform === 'win32' && !custom.startsWith('\\\\.\\pipe\\')) {
        return `\\\\.\\pipe\\${custom}`;
      }
      return custom;
    }

    if (process.platform === 'win32') {
      const user = (os.userInfo().username || 'default')
        .replace(/[^a-zA-Z0-9_-]/g, '_')
        .toLowerCase();
      return `\\\\.\\pipe\\pocketpilot-runtime-${user}`;
    }

    const dataDir = process.env.AGENT_REMOTE_DATA
      ? path.resolve(process.env.AGENT_REMOTE_DATA)
      : path.resolve(process.cwd(), '.data');
    return path.join(dataDir, 'runtime.sock');
  }

  get isConnected(): boolean {
    return this.connected;
  }

  get ipcEndpoint(): string {
    return this.endpoint;
  }

  async start(): Promise<void> {
    if (this.connected || this.connecting) return;
    this.connecting = true;

    try {
      await this.tryConnectOnce();
    } catch {
      this.spawnDetachedRuntime();
      for (let attempt = 0; attempt < 15 && !this.disposed; attempt++) {
        await sleep(400);
        try {
          await this.tryConnectOnce();
          break;
        } catch {
          // wait for runtime startup
        }
      }
    } finally {
      this.connecting = false;
      if (!this.connected && !this.disposed) {
        this.scheduleReconnect();
      }
    }
  }

  async call<T = unknown>(method: string, params?: Record<string, unknown>): Promise<T> {
    if (!this.connected || !this.socket) {
      await this.start();
    }
    if (!this.connected || !this.socket) {
      throw new Error('PocketPilot runtime is not connected.');
    }

    const id = this.nextId++;
    const payload = JSON.stringify({ jsonrpc: '2.0', id, method, params: params ?? null });

    return new Promise<T>((resolve, reject) => {
      const timer = setTimeout(() => {
        if (this.pending.delete(id)) {
          reject(new Error(`IPC request '${method}' timed out.`));
        }
      }, method === 'missions.verification.run' ? 630000 : 30000);

      this.pending.set(id, {
        resolve: (val) => {
          clearTimeout(timer);
          resolve(val as T);
        },
        reject: (err) => {
          clearTimeout(timer);
          reject(err);
        },
      });

      this.socket!.write(payload + '\n', (err) => {
        if (err && this.pending.delete(id)) {
          clearTimeout(timer);
          reject(err);
        }
      });
    });
  }

  dispose(): void {
    this.disposed = true;
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    this.socket?.destroy();
    this.socket = null;
    this.connected = false;
  }

  private tryConnectOnce(): Promise<void> {
    return new Promise((resolve, reject) => {
      const socket = net.createConnection(this.endpoint);
      let settled = false;

      const onError = (err: Error) => {
        if (!settled) {
          settled = true;
          socket.destroy();
          reject(err);
        }
      };

      socket.once('error', onError);
      socket.once('connect', () => {
        settled = true;
        socket.off('error', onError);
        this.attachSocket(socket);
        resolve();
      });
    });
  }

  private attachSocket(socket: net.Socket): void {
    this.socket = socket;
    this.connected = true;
    this.buffer = '';
    this.emit('connection', true);

    socket.setEncoding('utf8');
    socket.on('data', (chunk: string) => {
      this.buffer += chunk;
      let idx = this.buffer.indexOf('\n');
      while (idx >= 0) {
        const line = this.buffer.slice(0, idx).trim();
        this.buffer = this.buffer.slice(idx + 1);
        if (line.length > 0) this.handleLine(line);
        idx = this.buffer.indexOf('\n');
      }
    });

    socket.on('close', () => {
      this.connected = false;
      this.socket = null;
      this.failAllPending(new Error('Disconnected from PocketPilot runtime.'));
      this.emit('connection', false);
      if (!this.disposed) this.scheduleReconnect();
    });

    socket.on('error', () => {
      // handled by close
    });

    void this.call('events.subscribe', {}).catch(() => {
      // will resubscribe on reconnect
    });
  }

  private handleLine(line: string): void {
    try {
      const msg = JSON.parse(line) as {
        id?: number;
        result?: unknown;
        error?: { message?: string };
        method?: string;
        params?: unknown;
      };

      if (typeof msg.id === 'number') {
        const pending = this.pending.get(msg.id);
        if (!pending) return;
        this.pending.delete(msg.id);
        if (msg.error) {
          pending.reject(new Error(msg.error.message || 'Runtime IPC error'));
        } else {
          pending.resolve(msg.result);
        }
        return;
      }

      if (msg.method === 'runtime.event' && msg.params) {
        this.emit('runtime-event', msg.params);
      }
    } catch {
      // ignore malformed frames
    }
  }

  private failAllPending(err: Error): void {
    for (const [id, pending] of this.pending.entries()) {
      this.pending.delete(id);
      pending.reject(err);
    }
  }

  private scheduleReconnect(): void {
    if (this.reconnectTimer || this.disposed) return;
    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = null;
      void this.start();
    }, 2000);
  }

  private spawnDetachedRuntime(): void {
    const repoRoot = path.resolve(__dirname, '..', '..', '..');
    const exeName = process.platform === 'win32' ? 'PocketPilot.exe' : 'PocketPilot';
    const packagedRuntime = process.resourcesPath
      ? path.join(process.resourcesPath, 'runtime', exeName)
      : undefined;

    const candidates = [
      process.env.POCKETPILOT_RUNTIME_BIN,
      packagedRuntime,
      path.join(repoRoot, 'src', 'PocketPilot.Cli', 'bin', 'Release', 'net10.0', exeName),
      path.join(repoRoot, 'src', 'PocketPilot.Cli', 'bin', 'Debug', 'net10.0', exeName),
      path.join(repoRoot, 'publish', exeName),
    ].filter((p): p is string => Boolean(p));

    const bin = candidates.find((p) => fs.existsSync(p));
    if (!bin) return;

    const workingDir = bin === packagedRuntime ? os.homedir() : repoRoot;
    const child = spawn(bin, [], {
      cwd: workingDir,
      detached: true,
      stdio: 'ignore',
      windowsHide: true,
      env: { ...process.env },
    });
    child.unref();
  }
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}
