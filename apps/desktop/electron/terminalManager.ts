import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { EventEmitter } from 'node:events';
import fs from 'node:fs';
import path from 'node:path';

export interface ShellProfile {
  id: string;
  label: string;
  shell: string;
  args: string[];
  kind: 'powershell' | 'cmd' | 'posix';
}

interface TerminalSession {
  id: string;
  cwd: string;
  profile: ShellProfile;
  proc: ChildProcessWithoutNullStreams;
  lineBuffer: string;
  cursor: number;
  history: string[];
  historyIndex: number;
  scrollback: string;
}

const MAX_SCROLLBACK = 64 * 1024;

// Windows PowerShell 5.1 defaults to the console OEM/ANSI code page for redirected
// stdio and for Get-Content on BOM-less files. Force UTF-8 so typed Unicode and
// UTF-8 file output survive round-trips through the terminal.
const POWERSHELL_UTF8_PRELUDE =
  '$u = [System.Text.UTF8Encoding]::new($false); ' +
  '[Console]::InputEncoding = $u; [Console]::OutputEncoding = $u; $OutputEncoding = $u; ' +
  "$PSDefaultParameterValues['Get-Content:Encoding'] = 'UTF8'; " +
  "$PSDefaultParameterValues['Select-String:Encoding'] = 'UTF8'; " +
  "$PSDefaultParameterValues['Import-Csv:Encoding'] = 'UTF8'";

function resolveLaunch(profile: ShellProfile): { shell: string; args: string[]; verbatim?: boolean } {
  if (process.platform === 'win32' && profile.kind === 'powershell') {
    // chcp must run before PowerShell starts: ConsoleHost captures Console.In's
    // encoding at startup, so setting InputEncoding from stdin is too late.
    const comspec = process.env.ComSpec || 'cmd.exe';
    const argLine = profile.args
      .map((arg) => (/\s/.test(arg) ? `"${arg}"` : arg))
      .join(' ');
    const command = `chcp 65001>nul & "${profile.shell}"${argLine ? ` ${argLine}` : ''}`;
    // windowsVerbatimArguments keeps cmd's quotes intact (Node otherwise
    // backslash-escapes them, which cmd.exe does not understand).
    return { shell: comspec, args: ['/d', '/s', '/c', command], verbatim: true };
  }
  return { shell: profile.shell, args: profile.args };
}

function killProcessTree(proc: ChildProcessWithoutNullStreams): void {
  if (process.platform === 'win32' && proc.pid) {
    try {
      // Shells may be wrapped (cmd -> powershell) or fork children (Git Bash),
      // so terminate the whole tree instead of only the direct child.
      spawn('taskkill', ['/PID', String(proc.pid), '/T', '/F'], {
        windowsHide: true,
        stdio: 'ignore',
      });
      return;
    } catch {
      // fall back to proc.kill below
    }
  }
  try {
    proc.kill();
  } catch {
    // already exited
  }
}

function findExecutable(candidates: string[], excludePattern?: RegExp): string | null {
  const pathEnv = process.env.PATH || '';
  const dirs = pathEnv.split(path.delimiter).filter(Boolean);

  for (const candidate of candidates) {
    if (!candidate) continue;
    if (path.isAbsolute(candidate)) {
      if (excludePattern?.test(candidate)) continue;
      if (fs.existsSync(candidate)) return candidate;
      continue;
    }
    for (const dir of dirs) {
      const full = path.join(dir, candidate);
      if (excludePattern?.test(full)) continue;
      if (fs.existsSync(full)) return full;
    }
  }
  return null;
}

function findGitBashWindows(): string | null {
  const candidates: string[] = [
    'C:\\Program Files\\Git\\bin\\bash.exe',
    'C:\\Program Files\\Git\\usr\\bin\\bash.exe',
    'C:\\Program Files (x86)\\Git\\bin\\bash.exe',
    'C:\\Program Files (x86)\\Git\\usr\\bin\\bash.exe',
  ];

  const localAppData = process.env.LOCALAPPDATA;
  if (localAppData) {
    candidates.push(
      path.join(localAppData, 'Programs', 'Git', 'bin', 'bash.exe'),
      path.join(localAppData, 'Programs', 'Git', 'usr', 'bin', 'bash.exe'),
    );
  }

  const userProfile = process.env.USERPROFILE;
  if (userProfile) {
    candidates.push(
      path.join(userProfile, 'scoop', 'apps', 'git', 'current', 'bin', 'bash.exe'),
      path.join(userProfile, 'scoop', 'apps', 'git', 'current', 'usr', 'bin', 'bash.exe'),
    );
  }

  // Derive Git Bash relative to git.exe on PATH (handles custom install drives/folders)
  const gitExe = findExecutable(['git.exe']);
  if (gitExe) {
    const gitRoot = path.resolve(path.dirname(gitExe), '..');
    candidates.push(
      path.join(gitRoot, 'bin', 'bash.exe'),
      path.join(gitRoot, 'usr', 'bin', 'bash.exe'),
    );
  }

  // Fallback to bash.exe on PATH, excluding System32\bash.exe (which is WSL, not Git Bash)
  candidates.push('bash.exe');

  return findExecutable(candidates, /[\\/]Windows[\\/]System32[\\/]bash\.exe$/i);
}

/**
 * Hosts interactive shell processes in Electron's main process so
 * terminals stay alive when the IDE window hides to the system tray.
 * Supports VS Code-style selectable shell profiles and full VT100 line-editing.
 */
export class TerminalManager extends EventEmitter {
  private sessions = new Map<string, TerminalSession>();

  listProfiles(): ShellProfile[] {
    const profiles: ShellProfile[] = [];

    if (process.platform === 'win32') {
      profiles.push({
        id: 'powershell',
        label: 'Windows PowerShell',
        shell: 'powershell.exe',
        args: ['-NoLogo', '-NoExit', '-Command', '-'],
        kind: 'powershell',
      });

      const pwsh = findExecutable([
        'pwsh.exe',
        'C:\\Program Files\\PowerShell\\7\\pwsh.exe',
        'C:\\Program Files (x86)\\PowerShell\\7\\pwsh.exe',
      ]);
      if (pwsh) {
        profiles.push({
          id: 'pwsh',
          label: 'PowerShell 7',
          shell: pwsh,
          args: ['-NoLogo', '-NoExit', '-Command', '-'],
          kind: 'powershell',
        });
      }

      profiles.push({
        id: 'cmd',
        label: 'Command Prompt',
        shell: process.env.ComSpec || 'cmd.exe',
        args: ['/Q', '/K'],
        kind: 'cmd',
      });

      const gitBash = findGitBashWindows();
      if (gitBash) {
        profiles.push({
          id: 'git-bash',
          label: 'Git Bash',
          shell: gitBash,
          args: ['--login'],
          kind: 'posix',
        });
      }

      const wsl = findExecutable([
        'wsl.exe',
        'C:\\Windows\\System32\\wsl.exe',
      ]);
      if (wsl) {
        profiles.push({
          id: 'wsl',
          label: 'WSL',
          shell: wsl,
          args: [],
          kind: 'posix',
        });
      }
    } else {
      const defaultShell = process.env.SHELL || '/bin/bash';
      profiles.push({
        id: 'default',
        label: path.basename(defaultShell),
        shell: defaultShell,
        args: ['-i'],
        kind: 'posix',
      });

      for (const candidate of [
        { id: 'zsh', label: 'Zsh', bins: ['/bin/zsh', '/usr/bin/zsh', 'zsh'] },
        { id: 'bash', label: 'Bash', bins: ['/bin/bash', '/usr/bin/bash', 'bash'] },
        { id: 'fish', label: 'Fish', bins: ['/usr/bin/fish', '/opt/homebrew/bin/fish', 'fish'] },
        { id: 'pwsh', label: 'PowerShell', bins: ['pwsh'] },
      ]) {
        const found = findExecutable(candidate.bins);
        if (found && found !== defaultShell) {
          profiles.push({
            id: candidate.id,
            label: candidate.label,
            shell: found,
            args: candidate.id === 'pwsh' ? ['-NoLogo', '-NoExit', '-Command', '-'] : ['-i'],
            kind: candidate.id === 'pwsh' ? 'powershell' : 'posix',
          });
        }
      }
    }

    return profiles;
  }

  create(
    id: string,
    cwd: string,
    profileId?: string,
  ): { id: string; cwd: string; profileId: string; profileLabel: string; scrollback?: string } {
    const existing = this.sessions.get(id);
    if (existing && !existing.proc.killed) {
      return {
        id: existing.id,
        cwd: existing.cwd,
        profileId: existing.profile.id,
        profileLabel: existing.profile.label,
        scrollback: existing.scrollback,
      };
    }

    const profiles = this.listProfiles();
    const profile =
      (profileId ? profiles.find((p) => p.id === profileId) : undefined) ??
      profiles[0];

    const resolvedCwd = cwd || process.cwd();
    const launch = resolveLaunch(profile);
    const proc = spawn(launch.shell, launch.args, {
      cwd: resolvedCwd,
      env: {
        ...process.env,
        TERM: 'xterm-256color',
        ...(profile.id === 'git-bash' ? { CHERE_INVOKING: '1' } : {}),
      },
      windowsHide: true,
      windowsVerbatimArguments: launch.verbatim,
    });

    const session: TerminalSession = {
      id,
      cwd: resolvedCwd,
      profile,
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
    proc.on('error', (err) => {
      emitOutput(`\x1b[31mFailed to start ${profile.label} (${profile.shell}): ${err.message}\x1b[0m\r\n`);
      this.sessions.delete(id);
      this.emit('exit', { id, code: -1 });
    });
    proc.on('exit', (code) => {
      this.sessions.delete(id);
      this.emit('exit', { id, code });
    });

    if (process.platform === 'win32' && profile.kind === 'powershell') {
      proc.stdin.write(`${POWERSHELL_UTF8_PRELUDE}\r\n`);
    }

    this.emitPrompt(session);

    return {
      id,
      cwd: resolvedCwd,
      profileId: profile.id,
      profileLabel: profile.label,
      scrollback: session.scrollback,
    };
  }

  write(id: string, data: string): void {
    const session = this.sessions.get(id);
    if (!session || session.proc.killed) return;

    if (data === '\x1b[A') {
      this.navigateHistory(session, -1);
      return;
    }
    if (data === '\x1b[B') {
      this.navigateHistory(session, 1);
      return;
    }
    if (data === '\x1b[D') {
      if (session.cursor > 0) {
        session.cursor--;
        this.emitRaw(session, '\x1b[D');
      }
      return;
    }
    if (data === '\x1b[C') {
      if (session.cursor < session.lineBuffer.length) {
        session.cursor++;
        this.emitRaw(session, '\x1b[C');
      }
      return;
    }
    if (data === '\x1b[3~') {
      if (session.cursor < session.lineBuffer.length) {
        const before = session.lineBuffer.slice(0, session.cursor);
        const after = session.lineBuffer.slice(session.cursor + 1);
        session.lineBuffer = before + after;
        this.emitRaw(session, `${after} \x1b[${after.length + 1}D`);
      }
      return;
    }
    if (data === '\x1b[H' || data === '\x01') {
      if (session.cursor > 0) {
        this.emitRaw(session, `\x1b[${session.cursor}D`);
        session.cursor = 0;
      }
      return;
    }
    if (data === '\x1b[F' || data === '\x05') {
      const delta = session.lineBuffer.length - session.cursor;
      if (delta > 0) {
        this.emitRaw(session, `\x1b[${delta}C`);
        session.cursor = session.lineBuffer.length;
      }
      return;
    }

    if (data.startsWith('\x1b')) return;

    for (let i = 0; i < data.length; i++) {
      const ch = data[i];

      if (ch === '\x7f' || ch === '\b') {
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
        session.lineBuffer = '';
        session.cursor = 0;
        session.historyIndex = -1;
        this.emitRaw(session, '^C\r\n');
        this.emitPrompt(session);
        continue;
      }

      if (ch === '\x15') {
        this.replaceCurrentLine(session, '');
        continue;
      }

      if (ch === '\x0c') {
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
          this.emitPrompt(session);
          continue;
        }

        if (session.profile.kind === 'powershell') {
          session.proc.stdin.write(
            `${command}; Write-Host -NoNewline ("PS " + (Get-Location).Path + "> ")\r\n`,
          );
        } else if (session.profile.kind === 'cmd') {
          session.proc.stdin.write(`${command}\r\necho %CD%^>\r\n`);
        } else {
          session.proc.stdin.write(`${command}\nprintf '%s $ ' "$(pwd)"\n`);
        }
        continue;
      }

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
    killProcessTree(session.proc);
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
    if (session.profile.kind === 'powershell') {
      this.emitRaw(session, `PS ${session.cwd}> `);
    } else if (session.profile.kind === 'cmd') {
      this.emitRaw(session, `${session.cwd}> `);
    } else {
      this.emitRaw(session, `${session.cwd} $ `);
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
