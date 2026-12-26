import { useEffect, useState } from 'react';
import { DiffEditor, type MonacoDiffEditor } from '@monaco-editor/react';
import type { GitFileDiffDto } from '../types';

const severities = ['Critical', 'Major', 'Minor', 'Info'] as const;
type Severity = typeof severities[number];
type Finding = { id: string; path: string; line: number; severity: Severity; message: string };
type Props = {
  missionId: string;
  candidateId: string | null;
  file: string;
  diff: GitFileDiffDto | null;
  language: string;
  sideBySide: boolean;
  onSelectFile: (path: string) => void;
};

/** Findings refer to lines in the modified candidate, and remain tied to its identity. */
export function MissionInlineReview({ missionId, candidateId, file, diff, language, sideBySide, onSelectFile }: Props) {
  const [findings, setFindings] = useState<Finding[]>([]);
  const [filter, setFilter] = useState<Severity | 'All'>('All');
  const [severity, setSeverity] = useState<Severity>('Major');
  const [line, setLine] = useState(1);
  const [message, setMessage] = useState('');
  const [editor, setEditor] = useState<MonacoDiffEditor | null>(null);
  const [jump, setJump] = useState<{ path: string; line: number; key: string } | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setFindings([]);
    setError('');
    setMessage('');
    setLine(1);
    setJump(null);
    if (!candidateId || !window.pocketpilot) return;
    let cancelled = false;
    void window.pocketpilot.call<Finding[]>('missions.findings.list', { missionId, candidateId })
      .then((items) => { if (!cancelled) setFindings(items); })
      .catch((reason: unknown) => { if (!cancelled) setError(reason instanceof Error ? reason.message : String(reason)); });
    return () => { cancelled = true; };
  }, [missionId, candidateId]);

  useEffect(() => {
    if (!editor || !diff) return;
    const modified = editor.getModifiedEditor();
    const click = modified.onMouseDown((event) => {
      if (event.target.position) setLine(event.target.position.lineNumber);
    });
    const decorations = modified.createDecorationsCollection(findings
      .filter((finding) => finding.path === file && (filter === 'All' || finding.severity === filter))
      .filter((finding) => finding.line <= (modified.getModel()?.getLineCount() ?? 0))
      .map((finding) => ({
        range: { startLineNumber: finding.line, startColumn: 1, endLineNumber: finding.line, endColumn: 1 },
        options: { isWholeLine: true, className: 'mission-finding-line', glyphMarginClassName: 'mission-finding-glyph',
          glyphMarginHoverMessage: { value: `${finding.severity}: ${finding.message.replace(/[\r\n]/g, ' ')}` } },
      })));
    return () => { click.dispose(); decorations.clear(); };
  }, [editor, diff, file, findings, filter]);

  useEffect(() => {
    if (!editor || !diff || !jump || jump.path !== file) return;
    const modified = editor.getModifiedEditor();
    const target = Math.min(jump.line, modified.getModel()?.getLineCount() ?? 1);
    modified.revealLineInCenter(target);
    modified.setPosition({ lineNumber: target, column: 1 });
  }, [editor, diff, jump, file]);

  const add = async () => {
    if (!window.pocketpilot || !candidateId || !message.trim() || !Number.isInteger(line) || line < 1) return;
    setBusy(true); setError('');
    try {
      const finding = await window.pocketpilot.call<Finding>('missions.findings.add', {
        missionId, candidateId, path: file, line, severity, message: message.trim(),
      });
      setFindings((current) => [...current, finding]);
      setMessage('');
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  };
  const remove = async (id: string) => {
    if (!window.pocketpilot || !candidateId) return;
    setBusy(true); setError('');
    try {
      await window.pocketpilot.call('missions.findings.remove', { missionId, candidateId, findingId: id });
      setFindings((current) => current.filter((finding) => finding.id !== id));
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  };
  const visible = findings.filter((finding) => filter === 'All' || finding.severity === filter);
  return <div>
    <style>{'.mission-finding-line { background: rgba(245, 158, 11, .15); } .mission-finding-glyph { background: #f59e0b; border-radius: 50%; width: 8px !important; height: 8px !important; margin: 4px 0 0 4px; }'}</style>
    {diff ? <div className="h-[min(60vh,42rem)] min-h-48">
      <DiffEditor height="100%" theme="vs-dark" language={language} original={diff.originalContent} modified={diff.modifiedContent}
        onMount={(instance) => setEditor(instance)}
        options={{ readOnly: true, renderSideBySide: sideBySide, glyphMargin: true, minimap: { enabled: false }, fontSize: 12, automaticLayout: true, scrollBeyondLastLine: false }} />
    </div> : <p className="px-3 py-4 text-xs text-zinc-400">Loading candidate file…</p>}
    {candidateId && <section aria-label="Candidate review findings" className="space-y-3 border-t border-zinc-800 p-3 text-xs">
      <form className="grid gap-2" onSubmit={(event) => { event.preventDefault(); void add(); }}>
        <h4 className="font-semibold text-zinc-100">Add inline finding</h4>
        <p className="text-zinc-400">Select a line in the modified file or enter its line number.</p>
        <div className="flex flex-wrap gap-2">
          <label>Line <input type="number" min={1} max={1000000} required value={line} onChange={(event) => setLine(Number(event.target.value))} className="w-20 rounded border border-zinc-700 bg-zinc-900 p-1" /></label>
          <label>Severity <select value={severity} onChange={(event) => setSeverity(event.target.value as Severity)} className="rounded border border-zinc-700 bg-zinc-900 p-1">
            {severities.map((value) => <option key={value}>{value}</option>)}
          </select></label>
        </div>
        <label>Finding<textarea required maxLength={2000} value={message} onChange={(event) => setMessage(event.target.value)} rows={2} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-900 p-2" /></label>
        <button type="submit" disabled={busy || !message.trim() || !file || !Number.isInteger(line) || line < 1} className="justify-self-start rounded border border-zinc-700 px-3 py-1 disabled:opacity-40">Save finding</button>
      </form>
      <label>Filter severity <select value={filter} onChange={(event) => setFilter(event.target.value as Severity | 'All')} className="rounded border border-zinc-700 bg-zinc-900 p-1">
        <option>All</option>{severities.map((value) => <option key={value}>{value}</option>)}
      </select></label>
      <ul aria-label="Review findings" className="space-y-2">
        {visible.map((finding) => <li key={finding.id} className="rounded border border-zinc-800 p-2">
          <div className="flex flex-wrap items-center gap-2">
            <button type="button" className="break-all text-left text-indigo-300 underline" onClick={() => {
              setLine(finding.line); setJump({ path: finding.path, line: finding.line, key: finding.id }); onSelectFile(finding.path);
            }}>{finding.path}:{finding.line}</button>
            <span className="rounded border border-zinc-700 px-1 text-zinc-300">{finding.severity}</span>
            <button type="button" disabled={busy} onClick={() => void remove(finding.id)} className="ml-auto text-zinc-400 hover:text-red-300">Remove</button>
          </div>
          <p className="mt-1 whitespace-pre-wrap break-words text-zinc-300">{finding.message}</p>
        </li>)}
        {!visible.length && <li className="text-zinc-400">No findings match this filter.</li>}
      </ul>
      {error && <p role="alert" className="text-red-300">{error}</p>}
    </section>}
  </div>;
}
