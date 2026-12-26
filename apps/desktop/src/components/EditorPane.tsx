import { useCallback, useEffect, useRef, useState } from 'react';
import Editor, { DiffEditor } from '@monaco-editor/react';
import { Save, FileCode2, GitCompare, X } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

function detectLanguage(filePath: string): string {
  const ext = filePath.split('.').pop()?.toLowerCase() ?? '';
  const map: Record<string, string> = {
    ts: 'typescript',
    tsx: 'typescript',
    js: 'javascript',
    jsx: 'javascript',
    cs: 'csharp',
    json: 'json',
    md: 'markdown',
    css: 'css',
    html: 'html',
    yml: 'yaml',
    yaml: 'yaml',
    py: 'python',
    sh: 'shell',
    ps1: 'powershell',
    xml: 'xml',
    csproj: 'xml',
    sql: 'sql',
  };
  return map[ext] ?? 'plaintext';
}

export function CodeEditorPane() {
  const { openFile, sessions, activeSessionId, saveOpenFile, closeOpenFile } = useRuntimeStore();
  const [draft, setDraft] = useState(openFile?.content ?? '');
  const [saving, setSaving] = useState(false);
  const [confirmClose, setConfirmClose] = useState(false);

  const session = sessions.find((s) => s.id === activeSessionId);

  useEffect(() => {
    setDraft(openFile?.content ?? '');
    setConfirmClose(false);
  }, [openFile?.relativePath, openFile?.content]);

  const dirty = Boolean(openFile && draft !== openFile.content);

  const handleSave = useCallback(async () => {
    if (!openFile || !session || saving) return;
    if (draft === openFile.content) return;
    setSaving(true);
    try {
      await saveOpenFile(session.cwd, draft);
    } finally {
      setSaving(false);
    }
  }, [openFile, session, saving, draft, saveOpenFile]);

  const handleRequestClose = useCallback(() => {
    if (!openFile) return;
    if (draft !== openFile.content) {
      setConfirmClose(true);
      return;
    }
    closeOpenFile();
  }, [openFile, draft, closeOpenFile]);

  const handleSaveAndClose = useCallback(async () => {
    if (!openFile || !session) return;
    setSaving(true);
    try {
      if (await saveOpenFile(session.cwd, draft)) {
        setConfirmClose(false);
        closeOpenFile();
      }
    } finally {
      setSaving(false);
    }
  }, [openFile, session, draft, saveOpenFile, closeOpenFile]);

  const handleSaveRef = useRef(handleSave);
  handleSaveRef.current = handleSave;
  const handleCloseRef = useRef(handleRequestClose);
  handleCloseRef.current = handleRequestClose;

  useEffect(() => {
    if (!openFile) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
        e.preventDefault();
        void handleSaveRef.current();
      } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'w') {
        e.preventDefault();
        handleCloseRef.current();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    const offCloseShortcut = window.pocketpilot?.onCloseShortcut?.(() => {
      handleCloseRef.current();
    });
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      offCloseShortcut?.();
    };
  }, [openFile]);

  if (!openFile || !session) {
    return (
      <div className="flex h-full flex-col items-center justify-center text-zinc-500 text-xs gap-2">
        <FileCode2 className="h-6 w-6 text-zinc-600" />
        Select a file from the right-hand explorer to view or edit it.
      </div>
    );
  }

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between border-b border-zinc-800 px-3 py-1.5 bg-zinc-950">
        <div className="flex items-center gap-2 text-xs text-zinc-300 min-w-0">
          <FileCode2 className="h-3.5 w-3.5 shrink-0 text-indigo-400" />
          <span className="truncate font-mono">{openFile.relativePath}</span>
          {dirty && <span className="h-2 w-2 shrink-0 rounded-full bg-amber-400" title="Unsaved changes" />}
        </div>
        <div className="flex items-center gap-1.5 shrink-0">
          <button
            onClick={() => void handleSave()}
            disabled={!dirty || saving}
            title="Save file (Ctrl+S)"
            className="inline-flex items-center gap-1 rounded bg-indigo-600 px-2.5 py-1 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
          >
            <Save className="h-3 w-3" />
            {saving ? 'Saving...' : 'Save'}
          </button>
          <button
            onClick={handleRequestClose}
            title="Close file (Ctrl+W)"
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {confirmClose && (
        <div className="flex items-center justify-between gap-2 border-b border-amber-500/30 bg-amber-950/40 px-3 py-1.5 text-xs text-amber-100">
          <span>You have unsaved changes in {openFile.relativePath}.</span>
          <div className="flex items-center gap-1.5 shrink-0">
            <button
              onClick={() => void handleSaveAndClose()}
              disabled={saving}
              className="rounded bg-indigo-600 px-2 py-0.5 text-[11px] font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
            >
              Save & Close
            </button>
            <button
              onClick={() => {
                setConfirmClose(false);
                closeOpenFile();
              }}
              className="rounded border border-rose-500/40 bg-rose-500/15 px-2 py-0.5 text-[11px] font-medium text-rose-200 hover:bg-rose-500/25"
            >
              Discard
            </button>
            <button
              onClick={() => setConfirmClose(false)}
              className="rounded px-2 py-0.5 text-[11px] text-zinc-300 hover:bg-zinc-800"
            >
              Cancel
            </button>
          </div>
        </div>
      )}

      <div className="flex-1">
        <Editor
          height="100%"
          theme="vs-dark"
          path={openFile.relativePath}
          language={detectLanguage(openFile.relativePath)}
          value={draft}
          onChange={(val) => setDraft(val ?? '')}
          onMount={(editor, monaco) => {
            editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => {
              void handleSaveRef.current();
            });
            editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyW, () => {
              handleCloseRef.current();
            });
          }}
          options={{
            minimap: { enabled: false },
            fontSize: 13,
            wordWrap: 'on',
            scrollBeyondLastLine: false,
            automaticLayout: true,
          }}
        />
      </div>
    </div>
  );
}

export function DiffViewerPane() {
  const { openDiff, addReviewComment, setActiveTab, closeOpenDiff } = useRuntimeStore();
  const [sideBySide, setSideBySide] = useState(true);
  const [selectionRange, setSelectionRange] = useState<{ start: number; end: number; snippet: string }>({
    start: 1,
    end: 1,
    snippet: '',
  });
  const [commentText, setCommentText] = useState('');
  const [showCommentBox, setShowCommentBox] = useState(false);

  if (!openDiff) {
    return (
      <div className="flex h-full flex-col items-center justify-center text-zinc-500 text-xs gap-2">
        <GitCompare className="h-6 w-6 text-zinc-600" />
        Click any changed file in the Changes panel to review its live diff.
      </div>
    );
  }

  const handleAttachComment = (e: React.FormEvent) => {
    e.preventDefault();
    const note = commentText.trim();
    if (!note) return;
    addReviewComment({
      filePath: openDiff.path,
      startLine: selectionRange.start,
      endLine: selectionRange.end,
      snippet: selectionRange.snippet,
      comment: note,
    });
    setCommentText('');
    setShowCommentBox(false);
    setActiveTab('chat');
  };

  const refLabel = openDiff.targetRef
    ? `${openDiff.baseRef ?? 'HEAD^'} -> ${openDiff.targetRef.slice(0, 7)}`
    : `${openDiff.baseRef ?? 'HEAD'} vs Working Tree (live)`;

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between gap-2 border-b border-zinc-800 px-3 py-1.5 bg-zinc-950 text-xs text-zinc-300">
        <div className="flex items-center gap-2 min-w-0">
          <GitCompare className="h-3.5 w-3.5 shrink-0 text-emerald-400" />
          <span className="truncate font-mono">{openDiff.path}</span>
          <span className="shrink-0 text-[11px] text-zinc-500">({refLabel})</span>
        </div>
        <div className="flex items-center gap-1.5 shrink-0">
          <button
            type="button"
            onClick={() => setShowCommentBox((v) => !v)}
            className="rounded border border-indigo-500/40 bg-indigo-500/15 px-2 py-0.5 text-[11px] font-medium text-indigo-200 hover:bg-indigo-500/25"
          >
            + Comment L{selectionRange.start}
            {selectionRange.end > selectionRange.start ? `-${selectionRange.end}` : ''}
          </button>
          <button
            type="button"
            onClick={() => setSideBySide((s) => !s)}
            className="rounded border border-zinc-800 bg-zinc-900 px-2 py-0.5 text-[11px] text-zinc-300 hover:bg-zinc-800"
          >
            {sideBySide ? 'Split' : 'Unified'}
          </button>
          <button
            type="button"
            onClick={closeOpenDiff}
            title="Close diff"
            className="rounded p-1 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {showCommentBox && (
        <form
          onSubmit={handleAttachComment}
          className="flex items-center gap-2 border-b border-zinc-800 bg-zinc-900/80 px-3 py-2"
        >
          <span className="shrink-0 rounded bg-zinc-800 px-1.5 py-0.5 font-mono text-[10px] text-indigo-300">
            {openDiff.path}:L{selectionRange.start}
            {selectionRange.end > selectionRange.start ? `-${selectionRange.end}` : ''}
          </span>
          <input
            type="text"
            autoFocus
            value={commentText}
            onChange={(e) => setCommentText(e.target.value)}
            placeholder="Write review feedback for the agent..."
            className="flex-1 rounded border border-zinc-700 bg-zinc-950 px-2.5 py-1 text-xs text-zinc-100 placeholder-zinc-500 focus:border-indigo-500 focus:outline-none"
          />
          <button
            type="submit"
            disabled={!commentText.trim()}
            className="rounded bg-indigo-600 px-2.5 py-1 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
          >
            Attach to Chat
          </button>
        </form>
      )}

      <div className="flex-1">
        <DiffEditor
          height="100%"
          theme="vs-dark"
          language={detectLanguage(openDiff.path)}
          original={openDiff.originalContent}
          modified={openDiff.modifiedContent}
          onMount={(editor) => {
            const modified = editor.getModifiedEditor();
            modified.onDidChangeCursorSelection((ev) => {
              const start = ev.selection.startLineNumber;
              const end = ev.selection.endLineNumber;
              const model = modified.getModel();
              const snippet = model
                ? model.getValueInRange({
                    startLineNumber: start,
                    startColumn: 1,
                    endLineNumber: Math.min(end, start + 15),
                    endColumn: model.getLineMaxColumn(Math.min(end, start + 15)),
                  })
                : '';
              setSelectionRange({ start, end, snippet });
            });
          }}
          options={{
            readOnly: true,
            renderSideBySide: sideBySide,
            minimap: { enabled: false },
            fontSize: 13,
            automaticLayout: true,
          }}
        />
      </div>
    </div>
  );
}
