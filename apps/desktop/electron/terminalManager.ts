import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { EventEmitter } from 'node:events';

interface TerminalSession {
  id: string;
  cwd: string;
  proc: ChildProcessWithoutNullStreams;
  lineBuffer: string;
  cursor: number;
  history: string[];
  historyIndex: number;
  scrollback: string;
}

const MAX_SCROLLBACK = 64 * 1024;

/**
 * Hosts interactive shell processes in Electron's main process so
 * terminals stay alive when the IDE window hides to the system tray.
 * Provides full VT100 line-editing, backspace, history, clear/cls, and
 * newline normalization over standard stdio pipes without native PTY addons.
 */
export class TerminalManager extends EventEmitter {
  private sessions = new Map<string, TerminalSession>();

  create(id: string, cwd: string): { id: string; cwd: string; scrollback?: string } {
    const existing = this.sessions.get(id);
    if (existing && !existing.proc.killed) {
      return { id: existing.id, cwd: existing.cwd, scrollback: existing.scrollback };
    }

    const resolvedCwd = cwd || process.cwd();
    const isWin = process.platform === 'win32';
    const shell = isWin ? 'powershell.exe' : process.env.SHELL || '/bin/bash';
    const args = isWin
      ? ['-NoLogo', '-NoExit', '-Command', '-']
      : ['-i'];

    const proc = spawn(shell, args, {
      cwd: resolvedCwd,
      env: { ...process.env, TERM: 'xterm-256color' },
      windowsHide: true,
    });

    const session: TerminalSession = {
      id,
      cwd: resolvedCwd,
      proc,
      lineBuffer: '',
      cursor: 0,
      history: [],
      historyIndex: -1,
      scrollback: '',
    };
    this.sessions.set(id, session);

    proc.stdout.setEncoding('utf8');
    proc.stderr.setEncoding('utf8');

    const emitOutput = (raw: string) => {
      const normalized = raw.replace(/\r?\n/g, '\r\n');
      this.appendScrollback(session, normalized);
      this.emit('data', { id, data: normalized });
    };

    proc.stdout.on('data', emitOutput);
    proc.stderr.on('data', (raw: string) => {
      emitOutput(`\x1b[31m${raw}\x1b[0m`);
    });
    proc.on('exit', (code) => {
      this.sessions.delete(id);
      this.emit('exit', { id, code });
    });

    if (isWin) {
      // Emit an initial prompt cleanly since `-Command -` does not print one automatically.
      this.emitPrompt(session);
    }

    return { id, cwd: resolvedCwd, scrollback: session.scrollback };
  }

  write(id: string, data: string): void {
    const session = this.sessions.get(id);
    if (!session || session.proc.killed) return;

    // Handle multi-byte ANSI escape sequences first
    if (data === '\x1b[A') {
      // Up arrow -> previous history
      this.navigateHistory(session, -1);
      return;
    }
    if (data === '\x1b[B') {
      // Down arrow -> next history
      this.navigateHistory(session, 1);
      return;
    }
    if (data === '\x1b[D') {
      // Left arrow
      if (session.cursor > 0) {
        session.cursor--;
        this.emitRaw(session, '\x1b[D');
      }
      return;
    }
    if (data === '\x1b[C') {
      // Right arrow
      if (session.cursor < session.lineBuffer.length) {
        session.cursor++;
        this.emitRaw(session, '\x1b[C');
      }
      return;
    }
    if (data === '\x1b[3~') {
      // Delete key
      if (session.cursor < session.lineBuffer.length) {
        const before = session.lineBuffer.slice(0, session.cursor);
        const after = session.lineBuffer.slice(session.cursor + 1);
        session.lineBuffer = before + after;
        this.emitRaw(session, `${after} \x1b[${after.length + 1}D`);
      }
      return;
    }
    if (data === '\x1b[H' || data === '\x01') {
      // Home / Ctrl+A
      if (session.cursor > 0) {
        this.emitRaw(session, `\x1b[${session.cursor}D`);
        session.cursor = 0;
      }
      return;
    }
    if (data === '\x1b[F' || data === '\x05') {
      // End / Ctrl+E
      const delta = session.lineBuffer.length - session.cursor;
      if (delta > 0) {
        this.emitRaw(session, `\x1b[${delta}C`);
        session.cursor = session.lineBuffer.length;
      }
      return;
    }

    // Ignore other unhandled escape sequences
    if (data.startsWith('\x1b')) return;

    for (let i = 0; i < data.length; i++) {
      const ch = data[i];

      if (ch === '\x7f' || ch === '\b') {
        // Backspace
        if (session.cursor > 0) {
          const before = session.lineBuffer.slice(0, session.cursor - 1);
          const after = session.lineBuffer.slice(session.cursor);
          session.lineBuffer = before + after;
          session.cursor--;
          if (after.length === 0) {
            this.emitRaw(session, '\b \b');
          } else {
            this.emitRaw(session, `\b${after} \x1b[${after.length + 1}D`);
          }
        }
        continue;
      }

      if (ch === '\x03') {
        // Ctrl+C: cancel current input line and show fresh prompt
        session.lineBuffer = '';
        session.cursor = 0;
        session.historyIndex = -1;
        this.emitRaw(session, '^C\r\n');
        this.emitPrompt(session);
        continue;
      }

      if (ch === '\x15') {
        // Ctrl+U: clear current line
        this.replaceCurrentLine(session, '');
        continue;
      }

      if (ch === '\x0c') {
        // Ctrl+L: clear screen
        session.scrollback = '';
        this.emitRaw(session, '\x1b[2J\x1b[H');
        this.emitPrompt(session);
        if (session.lineBuffer.length > 0) {
          this.emitRaw(session, session.lineBuffer);
          const back = session.lineBuffer.length - session.cursor;
          if (back > 0) this.emitRaw(session, `\x1b[${back}D`);
        }
        continue;
      }

      if (ch === '\r' || ch === '\n') {
        // Skip LF immediately following CR in pasted CRLF
        if (ch === '\n' && i > 0 && data[i - 1] === '\r') continue;

        const command = session.lineBuffer;
        session.lineBuffer = '';
        session.cursor = 0;
        session.historyIndex = -1;

        this.emitRaw(session, '\r\n');

        const trimmed = command.trim();
        if (trimmed.length > 0) {
          if (session.history[session.history.length - 1] !== trimmed) {
            session.history.push(trimmed);
            if (session.history.length > 200) session.history.shift();
          }
        }

        if (trimmed.toLowerCase() === 'cls' || trimmed.toLowerCase() === 'clear') {
          session.scrollback = '';
          this.emitRaw(session, '\x1b[2J\x1b[H');
          this.emitPrompt(session);
          continue;
        }

        if (trimmed.length === 0) {
          if (process.platform === 'win32') {
            this.emitPrompt(session);
          } else {
            session.proc.stdin.write('\n');
          }
          continue;
        }

        if (process.platform === 'win32') {
          // Run command and print a clean prompt marker after completion
          session.proc.stdin.write(`${command}; Write-Host -NoNewline ("PS " + (Get-Location).Path + "> ")\r\n`);
        } else {
          session.proc.stdin.write(`${command}\n`);
        }
        continue;
      }

      // Printable character (ignore other control chars)
      if (ch >= ' ' || ch === '\t') {
        const insert = ch === '\t' ? '  ' : ch;
        const before = session.lineBuffer.slice(0, session.cursor);
        const after = session.lineBuffer.slice(session.cursor);
        session.lineBuffer = before + insert + after;
        session.cursor += insert.length;
        if (after.length === 0) {
          this.emitRaw(session, insert);
        } else {
          this.emitRaw(session, `${insert}${after}\x1b[${after.length}D`);
        }
      }
    }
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

  private navigateHistory(session: TerminalSession, direction: -1 | 1): void {
    if (session.history.length === 0) return;

    if (direction === -1) {
      if (session.historyIndex === -1) {
        session.historyIndex = session.history.length - 1;
      } else if (session.historyIndex > 0) {
        session.historyIndex--;
      }
      this.replaceCurrentLine(session, session.history[session.historyIndex] ?? '');
    } else {
      if (session.historyIndex === -1) return;
      if (session.historyIndex < session.history.length - 1) {
        session.historyIndex++;
        this.replaceCurrentLine(session, session.history[session.historyIndex] ?? '');
      } else {
        session.historyIndex = -1;
        this.replaceCurrentLine(session, '');
      }
    }
  }

  private replaceCurrentLine(session: TerminalSession, nextText: string): void {
    const moveLeft = session.cursor > 0 ? `\x1b[${session.cursor}D` : '';
    const clearLen = session.lineBuffer.length;
    const clearSeq = clearLen > 0 ? `${' '.repeat(clearLen)}\x1b[${clearLen}D` : '';
    session.lineBuffer = nextText;
    session.cursor = nextText.length;
    this.emitRaw(session, `${moveLeft}${clearSeq}${nextText}`);
  }

  private emitPrompt(session: TerminalSession): void {
    if (process.platform === 'win32') {
      this.emitRaw(session, `PS ${session.cwd}> `);
    }
  }

  private emitRaw(session: TerminalSession, data: string): void {
    this.appendScrollback(session, data);
    this.emit('data', { id: session.id, data });
  }

  private appendScrollback(session: TerminalSession, chunk: string): void {
    session.scrollback += chunk;
    if (session.scrollback.length > MAX_SCROLLBACK) {
      session.scrollback = session.scrollback.slice(session.scrollback.length - MAX_SCROLLBACK);
    }
  }
}
