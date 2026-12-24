import { useEffect, useState } from 'react';
import Editor, { DiffEditor } from '@monaco-editor/react';
import { Save, FileCode2, GitCompare } from 'lucide-react';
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
  const { openFile, sessions, activeSessionId, saveOpenFile } = useRuntimeStore();
  const [draft, setDraft] = useState(openFile?.content ?? '');
  const [saving, setSaving] = useState(false);

  const session = sessions.find((s) => s.id === activeSessionId);

  useEffect(() => {
    setDraft(openFile?.content ?? '');
  }, [openFile?.relativePath, openFile?.content]);

  if (!openFile || !session) {
    return (
      <div className="flex h-full flex-col items-center justify-center text-zinc-500 text-xs gap-2">
        <FileCode2 className="h-6 w-6 text-zinc-600" />
        Select a file from the right-hand explorer to view or edit it.
      </div>
    );
  }

  const dirty = draft !== openFile.content;

  const handleSave = async () => {
    setSaving(true);
    await saveOpenFile(session.cwd, draft);
    setSaving(false);
  };

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between border-b border-zinc-800 px-3 py-1.5 bg-zinc-950">
        <div className="flex items-center gap-2 text-xs text-zinc-300">
          <FileCode2 className="h-3.5 w-3.5 text-indigo-400" />
          <span className="font-mono">{openFile.relativePath}</span>
          {dirty && <span className="h-2 w-2 rounded-full bg-amber-400" title="Unsaved changes" />}
        </div>
        <button
          onClick={() => void handleSave()}
          disabled={!dirty || saving}
          className="inline-flex items-center gap-1 rounded bg-indigo-600 px-2.5 py-1 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-40"
        >
          <Save className="h-3 w-3" />
          {saving ? 'Saving...' : 'Save'}
        </button>
      </div>
      <div className="flex-1">
        <Editor
          height="100%"
          theme="vs-dark"
          path={openFile.relativePath}
          language={detectLanguage(openFile.relativePath)}
          value={draft}
          onChange={(val) => setDraft(val ?? '')}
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
  const { openDiff } = useRuntimeStore();

  if (!openDiff) {
    return (
      <div className="flex h-full flex-col items-center justify-center text-zinc-500 text-xs gap-2">
        <GitCompare className="h-6 w-6 text-zinc-600" />
        Click any changed file in the Changes panel to review its side-by-side diff.
      </div>
    );
  }

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center gap-2 border-b border-zinc-800 px-3 py-1.5 bg-zinc-950 text-xs text-zinc-300">
        <GitCompare className="h-3.5 w-3.5 text-emerald-400" />
        <span className="font-mono">{openDiff.path}</span>
        <span className="text-zinc-500">(HEAD vs Working Tree)</span>
      </div>
      <div className="flex-1">
        <DiffEditor
          height="100%"
          theme="vs-dark"
          language={detectLanguage(openDiff.path)}
          original={openDiff.originalContent}
          modified={openDiff.modifiedContent}
          options={{
            readOnly: true,
            renderSideBySide: true,
            minimap: { enabled: false },
            fontSize: 13,
            automaticLayout: true,
          }}
        />
      </div>
    </div>
  );
}
