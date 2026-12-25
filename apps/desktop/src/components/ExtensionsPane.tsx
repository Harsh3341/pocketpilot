import { useEffect, useMemo, useState } from 'react';
import { BookOpen, Boxes, CirclePlay, Plus, RefreshCw, Save, Workflow, X } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { FileEntryDto, WorkspaceDto } from '../types';

type Kind = 'skill' | 'plugin' | 'workflow';
type Item = { kind: Kind; name: string; path: string; description: string };

const roots = [
  '.agents/skills', '.claude/skills', '.claude/plugins', '.pocketpilot/workflows',
];
const slugify = (value: string) => value.trim().toLowerCase().replace(/[^a-z0-9-]+/g, '-').replace(/^-|-$/g, '');

export function ExtensionsPane() {
  const { workspaces, sessions, activeSessionId, createSession, startTurn } = useRuntimeStore();
  const activeSession = sessions.find((session) => session.id === activeSessionId);
  const [workspacePath, setWorkspacePath] = useState(activeSession?.cwd ?? workspaces[0]?.rootPath ?? '');
  const [items, setItems] = useState<Item[]>([]);
  const [selected, setSelected] = useState<Item | null>(null);
  const [content, setContent] = useState('');
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [dialog, setDialog] = useState<Kind | null>(null);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [draft, setDraft] = useState('');
  const [target, setTarget] = useState<'both' | 'claude' | 'codex'>('both');

  useEffect(() => {
    if (activeSession?.cwd) setWorkspacePath(activeSession.cwd);
  }, [activeSession?.cwd]);

  const refresh = async () => {
    if (!workspacePath || !window.pocketpilot) return;
    setLoading(true);
    try {
      const found: Item[] = [];
      for (const root of roots) {
        let entries: FileEntryDto[];
        try { entries = await window.pocketpilot.call<FileEntryDto[]>('files.tree', { cwd: workspacePath, relativePath: root }); }
        catch { continue; }
        for (const entry of entries) {
          if (entry.isDirectory && root.endsWith('/skills')) {
            const path = `${root}/${entry.name}/SKILL.md`;
            try {
              const file = await window.pocketpilot.call<{content:string}>('files.read', { cwd: workspacePath, relativePath: path });
              found.push({ kind: 'skill', name: entry.name, path, description: file.content.split('\n').find((line) => line.trim() && !line.startsWith('#'))?.trim() ?? 'Skill instructions' });
            } catch { /* incomplete skill directory */ }
          } else if (entry.isDirectory && root === '.claude/plugins') {
            const path = `${root}/${entry.name}/.claude-plugin/plugin.json`;
            try {
              const file = await window.pocketpilot.call<{content:string}>('files.read', { cwd: workspacePath, relativePath: path });
              const manifest = JSON.parse(file.content) as {name?:string; description?:string};
              found.push({ kind: 'plugin', name: manifest.name ?? entry.name, path: `${root}/${entry.name}/skills/${entry.name}/SKILL.md`, description: manifest.description ?? 'Claude Code plugin' });
            } catch { /* only show complete Claude plugins */ }
          } else if (!entry.isDirectory && root === '.pocketpilot/workflows' && entry.name.toLowerCase().endsWith('.md')) {
            const path = `${root}/${entry.name}`;
            const file = await window.pocketpilot.call<{content:string}>('files.read', { cwd: workspacePath, relativePath: path });
            found.push({ kind: 'workflow', name: entry.name.replace(/\.md$/i, ''), path, description: file.content.split('\n').find((line) => line.trim() && !line.startsWith('#'))?.trim() ?? 'Workflow prompt' });
          }
        }
      }
      setItems(found.sort((a, b) => a.kind.localeCompare(b.kind) || a.name.localeCompare(b.name)));
      if (selected) {
        const updated = found.find((item) => item.path === selected.path);
        if (updated) {
          const file = await window.pocketpilot.call<{content:string}>('files.read', { cwd: workspacePath, relativePath: updated.path });
          setSelected(updated); setContent(file.content);
        } else { setSelected(null); setContent(''); }
      }
      setNotice('');
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setLoading(false); }
  };

  useEffect(() => { void refresh(); }, [workspacePath]);

  const grouped = useMemo(() => ({
    plugin: items.filter((item) => item.kind === 'plugin'),
    skill: items.filter((item) => item.kind === 'skill'),
    workflow: items.filter((item) => item.kind === 'workflow'),
  }), [items]);

  const openItem = async (item: Item) => {
    if (!window.pocketpilot) return;
    try {
      const file = await window.pocketpilot.call<{content:string}>('files.read', { cwd: workspacePath, relativePath: item.path });
      setSelected(item); setContent(file.content); setNotice('');
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
  };

  const save = async () => {
    if (!selected || !window.pocketpilot) return;
    setBusy(true);
    try {
      await window.pocketpilot.call('files.write', { cwd: workspacePath, relativePath: selected.path, content });
      setNotice('Saved'); await refresh();
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };

  const create = async () => {
    if (!window.pocketpilot || !workspacePath || !slugify(name)) return;
    const slug = slugify(name);
    const body = dialog === 'skill' || dialog === 'plugin'
      ? `---\nname: ${slug}\ndescription: ${description.trim() || name.trim()}\n---\n\n# ${name.trim()}\n\n${draft.trim() || 'Describe the steps and expected result.'}\n`
      : `# ${name.trim()}\n\n${description.trim()}\n\n${draft.trim() || 'Describe the steps and expected result.'}\n`;
    setBusy(true);
    try {
      if (dialog === 'workflow') {
        const path = `.pocketpilot/workflows/${slug}.md`;
        await window.pocketpilot.call('files.write', { cwd: workspacePath, relativePath: path, content: body });
      } else if (dialog === 'skill') {
        const destinations = target === 'both' ? ['.agents/skills', '.claude/skills'] : [target === 'codex' ? '.agents/skills' : '.claude/skills'];
        for (const root of destinations) await window.pocketpilot.call('files.write', { cwd: workspacePath, relativePath: `${root}/${slug}/SKILL.md`, content: body });
      } else {
        const root = `.claude/plugins/${slug}`;
        await window.pocketpilot.call('files.write', { cwd: workspacePath, relativePath: `${root}/.claude-plugin/plugin.json`, content: JSON.stringify({ name: slug, description: description.trim() || name.trim(), version: '1.0.0' }, null, 2) });
        await window.pocketpilot.call('files.write', { cwd: workspacePath, relativePath: `${root}/skills/${slug}/SKILL.md`, content: body });
      }
      setDialog(null); setName(''); setDescription(''); setDraft('');
      await refresh(); setNotice(`${dialog === 'workflow' ? 'Workflow' : dialog === 'plugin' ? 'Plugin' : 'Skill'} created`);
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };

  const runWorkflow = async (item: Item) => {
    if (!window.pocketpilot) return;
    const file = await window.pocketpilot.call<{content:string}>('files.read', { cwd: workspacePath, relativePath: item.path });
    const provider = activeSession?.provider ?? useRuntimeStore.getState().status?.providers[0] ?? 'claude';
    const session = activeSession?.cwd === workspacePath ? activeSession : await createSession(provider, workspacePath, item.name);
    if (!session) return;
    await startTurn(session.id, `Run the following saved workflow in order. Follow its steps and report progress as you work.\n\n${file.content}`);
  };

  const currentWorkspace = workspaces.find((workspace) => workspace.rootPath === workspacePath);

  return <div className="flex h-full min-h-0 flex-col bg-zinc-950 text-zinc-100">
    <header className="flex items-center justify-between border-b border-zinc-800 px-5 py-3">
      <div><h1 className="text-sm font-semibold">Plugins, skills & workflows</h1><p className="mt-0.5 text-xs text-zinc-500">Workspace assets compatible with Claude Code and Codex</p></div>
      <div className="flex items-center gap-2">
        <select aria-label="Workspace" value={workspacePath} onChange={(event) => { setWorkspacePath(event.target.value); setSelected(null); }} className="max-w-56 rounded border border-zinc-700 bg-zinc-900 px-2 py-1.5 text-xs">
          {workspaces.map((workspace: WorkspaceDto) => <option key={workspace.id} value={workspace.rootPath}>{workspace.name}</option>)}
          {!workspaces.length && <option value="">Open a workspace first</option>}
        </select>
        <button onClick={() => void refresh()} disabled={loading || !workspacePath} title="Refresh" className="rounded border border-zinc-700 p-1.5 text-zinc-400 hover:text-white disabled:opacity-40"><RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} /></button>
        <button onClick={() => { setDialog('plugin'); setName(''); setDescription(''); setDraft(''); }} disabled={!workspacePath} className="inline-flex items-center gap-1 rounded bg-indigo-600 px-2.5 py-1.5 text-xs font-medium hover:bg-indigo-500 disabled:opacity-40"><Plus className="h-3.5 w-3.5" /> Add</button>
      </div>
    </header>
    <div className="flex min-h-0 flex-1">
      <aside className="w-72 shrink-0 overflow-y-auto border-r border-zinc-800 p-3">
        {(['plugin', 'skill', 'workflow'] as Kind[]).map((kind) => <section key={kind} className="mb-5">
          <div className="mb-1 flex items-center justify-between px-1 text-[11px] font-semibold uppercase tracking-wide text-zinc-500"><span>{kind}s</span><button onClick={() => { setDialog(kind); setName(''); setDescription(''); setDraft(''); }} title={`Create ${kind}`} className="rounded p-1 hover:bg-zinc-800 hover:text-white"><Plus className="h-3 w-3" /></button></div>
          {grouped[kind].length ? grouped[kind].map((item) => <button key={item.path} onClick={() => void openItem(item)} className={`mb-0.5 flex w-full items-start gap-2 rounded px-2 py-2 text-left ${selected?.path === item.path ? 'bg-zinc-800 text-white' : 'text-zinc-300 hover:bg-zinc-900'}`}>
            {kind === 'plugin' ? <Boxes className="mt-0.5 h-3.5 w-3.5 shrink-0 text-indigo-300" /> : kind === 'skill' ? <BookOpen className="mt-0.5 h-3.5 w-3.5 shrink-0 text-emerald-300" /> : <Workflow className="mt-0.5 h-3.5 w-3.5 shrink-0 text-amber-300" />}
            <span className="min-w-0"><span className="block truncate text-xs font-medium">{item.name}</span><span className="mt-0.5 block truncate text-[10px] text-zinc-500">{item.description}</span></span>
          </button>) : <p className="px-2 py-1 text-[11px] text-zinc-600">Nothing here yet</p>}
        </section>)}
      </aside>
      <section className="flex min-w-0 flex-1 flex-col">
        {selected ? <>
          <div className="flex items-center justify-between border-b border-zinc-800 px-4 py-2"><div className="min-w-0"><div className="truncate text-xs font-medium">{selected.name}</div><div className="truncate text-[10px] text-zinc-500">{selected.path}</div></div><div className="flex gap-2">{selected.kind === 'workflow' && <button onClick={() => void runWorkflow(selected)} className="inline-flex items-center gap-1 rounded bg-emerald-700 px-2.5 py-1 text-xs hover:bg-emerald-600"><CirclePlay className="h-3.5 w-3.5" /> Run</button>}<button onClick={() => void save()} disabled={busy} className="inline-flex items-center gap-1 rounded bg-zinc-800 px-2.5 py-1 text-xs hover:bg-zinc-700"><Save className="h-3.5 w-3.5" /> Save</button></div></div>
          <textarea value={content} onChange={(event) => setContent(event.target.value)} spellCheck={false} aria-label={`Edit ${selected.name}`} className="min-h-0 flex-1 resize-none bg-zinc-950 p-4 font-mono text-xs leading-5 text-zinc-200 outline-none" />
        </> : <div className="m-auto max-w-md px-6 text-center"><Workflow className="mx-auto h-8 w-8 text-zinc-700" /><h2 className="mt-3 text-sm font-medium">Manage agent extensions</h2><p className="mt-1 text-xs leading-5 text-zinc-500">Create reusable skills for Claude Code and Codex, package a Claude Code plugin, or save and run workspace workflows.</p>{currentWorkspace && <p className="mt-3 truncate text-[10px] text-zinc-600">{currentWorkspace.rootPath}</p>}</div>}
        {notice && <div className="border-t border-zinc-800 px-4 py-2 text-xs text-zinc-400">{notice}</div>}
      </section>
    </div>
    {dialog && <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4"><div className="w-full max-w-xl rounded-lg border border-zinc-700 bg-zinc-900 shadow-xl"><div className="flex items-center justify-between border-b border-zinc-800 px-4 py-3"><h2 className="text-sm font-semibold">Create {dialog}</h2><button onClick={() => setDialog(null)} className="text-zinc-400 hover:text-white"><X className="h-4 w-4" /></button></div><div className="space-y-3 p-4"><label className="block text-xs text-zinc-400">Name<input autoFocus value={name} onChange={(event) => setName(event.target.value)} placeholder={dialog === 'workflow' ? 'Release checklist' : 'Review changes'} className="mt-1 w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-zinc-100 outline-none focus:border-indigo-500" /></label><label className="block text-xs text-zinc-400">Description<input value={description} onChange={(event) => setDescription(event.target.value)} placeholder="What should this do?" className="mt-1 w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-zinc-100 outline-none focus:border-indigo-500" /></label>{dialog === 'skill' && <label className="block text-xs text-zinc-400">Install for<select value={target} onChange={(event) => setTarget(event.target.value as typeof target)} className="mt-1 block rounded border border-zinc-700 bg-zinc-950 px-2 py-1.5 text-xs"><option value="both">Claude Code and Codex</option><option value="claude">Claude Code</option><option value="codex">Codex</option></select></label>}<label className="block text-xs text-zinc-400">{dialog === 'workflow' ? 'Workflow steps' : 'Instructions'}<textarea value={draft} onChange={(event) => setDraft(event.target.value)} rows={8} placeholder={'1. Inspect the current workspace\n2. Make the requested changes\n3. Summarize the result'} className="mt-1 w-full resize-y rounded border border-zinc-700 bg-zinc-950 p-3 font-mono text-xs leading-5 text-zinc-200 outline-none focus:border-indigo-500" /></label><p className="text-[10px] text-zinc-500">{dialog === 'plugin' ? 'Creates a Claude Code plugin manifest and bundled skill in .claude/plugins.' : dialog === 'skill' ? 'Creates standard SKILL.md files in .agents/skills and/or .claude/skills.' : 'Workflows are saved as Markdown prompts and run in a PocketPilot agent session.'}</p></div><div className="flex justify-end gap-2 border-t border-zinc-800 px-4 py-3"><button onClick={() => setDialog(null)} className="rounded px-3 py-1.5 text-xs text-zinc-400 hover:bg-zinc-800">Cancel</button><button onClick={() => void create()} disabled={busy || !slugify(name)} className="rounded bg-indigo-600 px-3 py-1.5 text-xs font-medium hover:bg-indigo-500 disabled:opacity-40">{busy ? 'Creating…' : 'Create'}</button></div></div></div>}
  </div>;
}
