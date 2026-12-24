import { contextBridge, ipcRenderer } from 'electron';

export interface PocketPilotBridgeApi {
  call<T = unknown>(method: string, params?: Record<string, unknown>): Promise<T>;
  getConnection(): Promise<{ connected: boolean; endpoint: string }>;
  pickFolder(): Promise<string | null>;
  onRuntimeEvent(cb: (event: unknown) => void): () => void;
  onConnectionChanged(cb: (state: { connected: boolean; endpoint: string }) => void): () => void;
  onCloseShortcut(cb: () => void): () => void;
  terminal: {
    listProfiles(): Promise<Array<{ id: string; label: string; shell: string; kind: string }>>;
    create(id: string, cwd: string, profileId?: string): Promise<{ id: string; cwd: string; profileId: string; profileLabel: string; scrollback?: string }>;
    write(id: string, data: string): Promise<void>;
    kill(id: string): Promise<void>;
    onData(cb: (payload: { id: string; data: string }) => void): () => void;
    onExit(cb: (payload: { id: string; code: number | null }) => void): () => void;
  };
}

const api: PocketPilotBridgeApi = {
  call: (method, params) => ipcRenderer.invoke('runtime:call', method, params),
  getConnection: () => ipcRenderer.invoke('runtime:connection'),
  pickFolder: () => ipcRenderer.invoke('dialog:pickFolder'),
  onRuntimeEvent: (cb) => {
    const listener = (_event: Electron.IpcRendererEvent, payload: unknown) => cb(payload);
    ipcRenderer.on('runtime:event', listener);
    return () => ipcRenderer.off('runtime:event', listener);
  },
  onConnectionChanged: (cb) => {
    const listener = (_event: Electron.IpcRendererEvent, state: { connected: boolean; endpoint: string }) => cb(state);
    ipcRenderer.on('runtime:connection-changed', listener);
    return () => ipcRenderer.off('runtime:connection-changed', listener);
  },
  onCloseShortcut: (cb) => {
    const listener = () => cb();
    ipcRenderer.on('editor:close-shortcut', listener);
    return () => ipcRenderer.off('editor:close-shortcut', listener);
  },
  terminal: {
    listProfiles: () => ipcRenderer.invoke('terminal:profiles'),
    create: (id, cwd, profileId) => ipcRenderer.invoke('terminal:create', id, cwd, profileId),
    write: (id, data) => ipcRenderer.invoke('terminal:write', id, data),
    kill: (id) => ipcRenderer.invoke('terminal:kill', id),
    onData: (cb) => {
      const listener = (_event: Electron.IpcRendererEvent, payload: { id: string; data: string }) => cb(payload);
      ipcRenderer.on('terminal:data', listener);
      return () => ipcRenderer.off('terminal:data', listener);
    },
    onExit: (cb) => {
      const listener = (_event: Electron.IpcRendererEvent, payload: { id: string; code: number | null }) => cb(payload);
      ipcRenderer.on('terminal:exit', listener);
      return () => ipcRenderer.off('terminal:exit', listener);
    },
  },
};

contextBridge.exposeInMainWorld('pocketpilot', api);
