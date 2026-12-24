import path from 'node:path';
import fs from 'node:fs';
import { app, BrowserWindow, dialog, ipcMain, Menu, nativeImage, Tray } from 'electron';
import { RuntimeBridge } from './runtimeBridge';
import { TerminalManager } from './terminalManager';

let mainWindow: BrowserWindow | null = null;
let tray: Tray | null = null;
let isQuitting = false;

const runtimeBridge = new RuntimeBridge();
const terminalManager = new TerminalManager();

function resolveAppIcon(): Electron.NativeImage {
  const candidates = [
    path.join(process.resourcesPath ?? '', 'icon.png'),
    path.join(__dirname, '..', 'build', 'icon.png'),
  ];
  for (const p of candidates) {
    if (p && fs.existsSync(p)) {
      const img = nativeImage.createFromPath(p);
      if (!img.isEmpty()) return img;
    }
  }
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16"><rect width="16" height="16" rx="4" fill="#4f46e5"/><circle cx="8" cy="8" r="4" fill="#ffffff"/></svg>`;
  return nativeImage.createFromDataURL(
    `data:image/svg+xml;base64,${Buffer.from(svg).toString('base64')}`,
  );
}

function createWindow(): BrowserWindow {
  const win = new BrowserWindow({
    width: 1440,
    height: 900,
    minWidth: 1024,
    minHeight: 680,
    backgroundColor: '#09090b',
    title: 'PocketPilot',
    icon: resolveAppIcon(),
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: false,
    },
  });

  const devUrl = process.env.VITE_DEV_SERVER_URL;
  if (devUrl) {
    void win.loadURL(devUrl);
  } else {
    void win.loadFile(path.join(__dirname, '..', 'dist', 'index.html'));
  }

  // Let Ctrl/Cmd+W close the open editor file in the renderer instead of closing the whole window.
  win.webContents.on('before-input-event', (event, input) => {
    if ((input.control || input.meta) && !input.alt && input.key.toLowerCase() === 'w' && input.type === 'keyDown') {
      event.preventDefault();
      win.webContents.send('editor:close-shortcut');
    }
  });

  // Closing the IDE window hides it to the system tray without stopping agents or runtime.
  win.on('close', (event) => {
    if (!isQuitting) {
      event.preventDefault();
      win.hide();
    }
  });

  win.on('closed', () => {
    mainWindow = null;
  });

  return win;
}

function createTray(): void {
  const icon = resolveAppIcon().resize({ width: 16, height: 16 });
  tray = new Tray(icon);
  tray.setToolTip('PocketPilot — Local Agentic IDE');

  const updateMenu = () => {
    const statusLabel = runtimeBridge.isConnected ? 'Runtime: Connected' : 'Runtime: Reconnecting...';
    const menu = Menu.buildFromTemplate([
      {
        label: 'Open PocketPilot',
        click: () => {
          if (!mainWindow) mainWindow = createWindow();
          mainWindow.show();
          mainWindow.focus();
        },
      },
      { label: statusLabel, enabled: false },
      { type: 'separator' },
      {
        label: 'Quit PocketPilot UI',
        click: () => {
          isQuitting = true;
          app.quit();
        },
      },
    ]);
    tray?.setContextMenu(menu);
  };

  updateMenu();
  runtimeBridge.on('connection', updateMenu);
  tray.on('double-click', () => {
    if (!mainWindow) mainWindow = createWindow();
    mainWindow.show();
    mainWindow.focus();
  });
}

function registerIpcHandlers(): void {
  ipcMain.handle('runtime:call', async (_event, method: string, params?: Record<string, unknown>) => {
    return runtimeBridge.call(method, params);
  });

  ipcMain.handle('runtime:connection', () => ({
    connected: runtimeBridge.isConnected,
    endpoint: runtimeBridge.ipcEndpoint,
  }));

  ipcMain.handle('dialog:pickFolder', async () => {
    const result = await dialog.showOpenDialog({
      properties: ['openDirectory'],
    });
    return result.canceled || result.filePaths.length === 0 ? null : result.filePaths[0];
  });

  ipcMain.handle('terminal:profiles', () => {
    return terminalManager.listProfiles();
  });

  ipcMain.handle('terminal:create', (_event, id: string, cwd: string, profileId?: string) => {
    return terminalManager.create(id, cwd, profileId);
  });

  ipcMain.handle('terminal:write', (_event, id: string, data: string) => {
    terminalManager.write(id, data);
  });

  ipcMain.handle('terminal:kill', (_event, id: string) => {
    terminalManager.kill(id);
  });

  runtimeBridge.on('runtime-event', (payload: unknown) => {
    mainWindow?.webContents.send('runtime:event', payload);
  });

  runtimeBridge.on('connection', (connected: boolean) => {
    mainWindow?.webContents.send('runtime:connection-changed', {
      connected,
      endpoint: runtimeBridge.ipcEndpoint,
    });
  });

  terminalManager.on('data', (payload: { id: string; data: string }) => {
    mainWindow?.webContents.send('terminal:data', payload);
  });

  terminalManager.on('exit', (payload: { id: string; code: number | null }) => {
    mainWindow?.webContents.send('terminal:exit', payload);
  });
}

const gotLock = app.requestSingleInstanceLock();
if (!gotLock) {
  app.quit();
} else {
  app.on('second-instance', () => {
    if (!mainWindow) mainWindow = createWindow();
    if (mainWindow.isMinimized()) mainWindow.restore();
    mainWindow.show();
    mainWindow.focus();
  });

  app.whenReady().then(async () => {
    registerIpcHandlers();
    createTray();
    mainWindow = createWindow();
    await runtimeBridge.start();
  });

  app.on('before-quit', () => {
    isQuitting = true;
    terminalManager.disposeAll();
    runtimeBridge.dispose();
  });

  app.on('window-all-closed', () => {
    // Stay resident in tray so closing the window never kills terminals or runtime connection.
  });
}
