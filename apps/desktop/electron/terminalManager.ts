import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { EventEmitter } from 'node:events';

interface TerminalSession {
  id: string;
  cwd: string;
  proc: ChildProcessWithoutNullStreams;
}

/**
 * Hosts interactive shell processes in Electron's main process so
 * terminals stay alive when the IDE window hides to the system tray.
 */
export class TerminalManager extends EventEmitter {
  private sessions = new Map<string, TerminalSession>();

  create(id: string, cwd: string): { id: string; cwd: string } {
    const existing = this.sessions.get(id);
    if (existing && !existing.proc.killed) {
      return { id: existing.id, cwd: existing.cwd };
    }

    const shell =
      process.platform === 'win32'
        ? 'powershell.exe'
        : process.env.SHELL || '/bin/bash';
    const args =
      process.platform === 'win32'
        ? ['-NoLogo', '-NoExit']
        : ['-i'];

    const proc = spawn(shell, args, {
      cwd: cwd || process.cwd(),
      env: { ...process.env, TERM: 'xterm-256color' },
      windowsHide: true,
    });

    const session: TerminalSession = { id, cwd, proc };
    this.sessions.set(id, session);

    proc.stdout.setEncoding('utf8');
    proc.stderr.setEncoding('utf8');

    proc.stdout.on('data', (data: string) => {
      this.emit('data', { id, data });
    });
    proc.stderr.on('data', (data: string) => {
      this.emit('data', { id, data });
    });
    proc.on('exit', (code) => {
      this.sessions.delete(id);
      this.emit('exit', { id, code });
    });

    return { id, cwd };
  }

  write(id: string, data: string): void {
    const session = this.sessions.get(id);
    if (!session || session.proc.killed) return;
    session.proc.stdin.write(data);
  }

  kill(id: string): void {
    const session = this.sessions.get(id);
    if (!session) return;
    this.sessions.delete(id);
    try {
      session.proc.kill();
    } catch {
      // already exited
    }
  }

  disposeAll(): void {
    for (const id of [...this.sessions.keys()]) {
      this.kill(id);
    }
  }
}
