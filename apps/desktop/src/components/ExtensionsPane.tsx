import { useEffect, useState } from 'react';
import { Activity, ArrowDown, ArrowUp, BookOpen, Boxes, Check, CirclePlay, Clock3, Download, Plus, RefreshCw, Save, Trash2, Workflow, X } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { AgentPluginCatalogEntryDto, AgentPluginManifestDto, AgentSkillDto, WorkflowDefinitionDto, WorkflowRunDto, WorkflowStepDto } from '../types';

type View = 'plugins' | 'skills' | 'workflows';
const uid = () => crypto.randomUUID().replaceAll('-', '');
const newStep = (kind: 'agent' | 'approval'): WorkflowStepDto => ({ id: uid(), kind, name: kind === 'agent' ? 'Agent task' : 'Approval gate', prompt: kind === 'agent' ? '' : null, requiresApproval: false });

export function ExtensionsPane() {
  const { workspaces, sessions, activeSessionId, status } = useRuntimeStore();
  const activeSession = sessions.find((session) => session.id === activeSessionId);
  const [view, setView] = useState<View>('plugins');
  const [workspacePath, setWorkspacePath] = useState(activeSession?.cwd ?? workspaces[0]?.rootPath ?? '');
  const [plugins, setPlugins] = useState<AgentPluginManifestDto[]>([]);
  const [skills, setSkills] = useState<AgentSkillDto[]>([]);
  const [workflows, setWorkflows] = useState<WorkflowDefinitionDto[]>([]);
  const [runs, setRuns] = useState<WorkflowRunDto[]>([]);
  const [selectedSkill, setSelectedSkill] = useState<AgentSkillDto | null>(null);
  const [skillEditor, setSkillEditor] = useState<{ name: string; description: string; content: string; scope: string; provider: string; overwrite: boolean } | null>(null);
  const [editing, setEditing] = useState<WorkflowDefinitionDto | null>(null);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [steps, setSteps] = useState<WorkflowStepDto[]>([]);
  const [source, setSource] = useState('');
  const [catalogUrl, setCatalogUrl] = useState('');
  const [catalog, setCatalog] = useState<AgentPluginCatalogEntryDto[]>([]);
  const [installMode, setInstallMode] = useState<'source' | 'catalog'>('source');
  const [installOpen, setInstallOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');

  useEffect(() => { if (activeSession?.cwd) setWorkspacePath(activeSession.cwd); }, [activeSession?.cwd]);
  useEffect(() => {
    if (view !== 'workflows' || !window.pocketpilot) return;
    const timer = window.setInterval(() => {
      void window.pocketpilot?.call<WorkflowRunDto[]>('workflows.runs.list').then(setRuns).catch(() => {});
    }, 1500);
    return () => window.clearInterval(timer);
  }, [view]);
  const refresh = async () => {
    if (!window.pocketpilot) return;
    try {
      const [p, s, w, r] = await Promise.all([
        window.pocketpilot.call<AgentPluginManifestDto[]>('plugins.list'),
        window.pocketpilot.call<AgentSkillDto[]>('skills.list', { workspacePath: workspacePath || undefined }),
        window.pocketpilot.call<WorkflowDefinitionDto[]>('workflows.list', { workspacePath: workspacePath || undefined }),
        window.pocketpilot.call<WorkflowRunDto[]>('workflows.runs.list'),
      ]);
      setPlugins(p); setSkills(s); setWorkflows(w); setRuns(r);
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
  };
  useEffect(() => { void refresh(); }, [workspacePath]);
  const providers = status?.providers ?? ['claude', 'codex'];
  const startEdit = (workflow?: WorkflowDefinitionDto) => {
    setEditing(workflow ?? null); setName(workflow?.name ?? ''); setDescription(workflow?.description ?? '');
    setSteps(workflow?.steps.map((step) => ({ ...step })) ?? [newStep('agent')]);
  };
  const saveWorkflow = async () => {
    if (!window.pocketpilot || !name.trim()) return;
    setBusy(true); setNotice('');
    try {
      await window.pocketpilot.call('workflows.save', { id: editing?.id, name: name.trim(), description: description.trim(), workspacePath: workspacePath || null, steps, enabled: true });
      setEditing(null); setName(''); setDescription(''); setSteps([]); await refresh(); setNotice('Workflow saved');
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };
  const install = async () => {
    if (!window.pocketpilot || !source.trim()) return;
    setBusy(true); setNotice('Installing and validating package…');
    try {
      const plugin = await window.pocketpilot.call<AgentPluginManifestDto>('plugins.install', { source: source.trim() });
      setInstallOpen(false); setSource(''); await refresh(); setNotice(`${plugin.name} installed`);
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };
  const loadCatalog = async () => {
    if (!window.pocketpilot || !catalogUrl.trim()) return;
    setBusy(true); setNotice('');
    try { setCatalog(await window.pocketpilot.call<AgentPluginCatalogEntryDto[]>('plugins.catalog', { url: catalogUrl.trim() })); }
    catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };
  const saveSkill = async () => {
    if (!window.pocketpilot || !skillEditor) return;
    setBusy(true);
    try {
      await window.pocketpilot.call('skills.save', { ...skillEditor, workspacePath: workspacePath || undefined });
      setSkillEditor(null); await refresh(); setNotice('Skill saved');
    } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };
  const runWorkflow = async (workflow: WorkflowDefinitionDto) => {
    if (!window.pocketpilot) return;
    setBusy(true);
    try { await window.pocketpilot.call('workflows.run', { workflowId: workflow.id }); await refresh(); setNotice(`Started ${workflow.name}`); }
    catch (error) { setNotice(error instanceof Error ? error.message : String(error)); }
    finally { setBusy(false); }
  };
  const updateStep = (index: number, change: Partial<WorkflowStepDto>) => setSteps((old) => old.map((step, i) => i === index ? { ...step, ...change } : step));

  return <div className="flex h-full min-h-0 flex-col bg-zinc-950 text-zinc-100">
    <header className="flex items-center justify-between border-b border-zinc-800 px-5 py-3">
      <div><h1 className="text-sm font-semibold">Agent extensions</h1><p className="mt-0.5 text-xs text-zinc-500">Manage installed packages, skills, and multi step workflows</p></div>
      <div className="flex items-center gap-2">
        <select aria-label="Workspace" value={workspacePath} onChange={(event) => setWorkspacePath(event.target.value)} className="max-w-56 rounded border border-zinc-700 bg-zinc-900 px-2 py-1.5 text-xs">
          {workspaces.map((ws) => <option key={ws.id} value={ws.rootPath}>{ws.name}</option>)}{!workspaces.length && <option value="">No workspace selected</option>}
        </select>
        <button onClick={() => void refresh()} title="Refresh" className="rounded border border-zinc-700 p-1.5 text-zinc-400 hover:text-white"><RefreshCw className="h-3.5 w-3.5" /></button>
        {view === 'plugins' && <button onClick={() => setInstallOpen(true)} className="inline-flex items-center gap-1 rounded bg-indigo-600 px-2.5 py-1.5 text-xs hover:bg-indigo-500"><Download className="h-3.5 w-3.5" /> Install plugin</button>}
        {view === 'workflows' && !editing && <button onClick={() => startEdit()} className="inline-flex items-center gap-1 rounded bg-indigo-600 px-2.5 py-1.5 text-xs hover:bg-indigo-500"><Plus className="h-3.5 w-3.5" /> New workflow</button>}
      </div>
    </header>
    <nav className="flex gap-1 border-b border-zinc-800 px-4 py-2">
      <Tab active={view === 'plugins'} icon={<Boxes />} label={`Plugins · ${plugins.length}`} onClick={() => { setView('plugins'); setEditing(null); }} />
      <Tab active={view === 'skills'} icon={<BookOpen />} label={`Skills · ${skills.length}`} onClick={() => { setView('skills'); setEditing(null); }} />
      <Tab active={view === 'workflows'} icon={<Workflow />} label="Workflows" onClick={() => { setView('workflows'); setEditing(null); }} />
    </nav>
    <main className="min-h-0 flex-1 overflow-y-auto p-5">
      {view === 'plugins' && <PluginList plugins={plugins} onInstall={() => setInstallOpen(true)} onRefresh={refresh} onUpdate={async (plugin) => { setBusy(true); try { await window.pocketpilot?.call('plugins.install', { source: plugin.source, updateExisting: true }); await refresh(); setNotice(`${plugin.name} updated. Review its bundled skills before enabling.`); } catch (error) { setNotice(error instanceof Error ? error.message : String(error)); } finally { setBusy(false); } }} />}
      {view === 'skills' && <SkillList skills={skills} selected={selectedSkill} onSelect={setSelectedSkill} onCreate={() => setSkillEditor({ name: '', description: '', content: '', scope: workspacePath ? 'workspace' : 'user', provider: 'both', overwrite: false })} onEdit={(skill) => setSkillEditor({ name: skill.name, description: skill.description, content: skill.content, scope: skill.scope, provider: skill.providers.length > 1 ? 'both' : skill.providers[0] ?? 'both', overwrite: true })} />}
      {view === 'workflows' && <div className="mx-auto max-w-4xl">
        {editing || (name && steps.length > 0)
          ? <WorkflowEditor title={editing ? `Edit ${editing.name}` : 'New workflow'} name={name} description={description} steps={steps} providers={providers} busy={busy} onName={setName} onDescription={setDescription} onSave={() => void saveWorkflow()} onCancel={() => { setEditing(null); setName(''); setSteps([]); }} onSteps={setSteps} onUpdateStep={updateStep} />
          : <WorkflowList workflows={workflows} runs={runs} busy={busy} onCreate={() => startEdit()} onEdit={startEdit} onRun={(workflow) => void runWorkflow(workflow)} onResume={async (run) => { await window.pocketpilot?.call('workflows.resume', { runId: run.id }); await refresh(); }} onCancel={async (run) => { await window.pocketpilot?.call('workflows.cancel', { runId: run.id }); await refresh(); }} onDelete={async (workflow) => { if (confirm(`Delete ${workflow.name}?`)) { await window.pocketpilot?.call('workflows.delete', { id: workflow.id }); await refresh(); } }} />}
        <p className="mt-4 text-[10px] text-zinc-600"><Clock3 className="mr-1 inline h-3 w-3" />Manual runs persist locally. Schedules and event triggers are a later phase.</p>
      </div>}
    </main>
    {notice && <div className="border-t border-zinc-800 px-5 py-2 text-xs text-zinc-400">{notice}</div>}
    {installOpen && <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4"><div className="w-full max-w-lg rounded-lg border border-zinc-700 bg-zinc-900 shadow-xl">
      <div className="flex items-center justify-between border-b border-zinc-800 px-4 py-3"><div><h2 className="text-sm font-semibold">Install agent package</h2><p className="mt-1 text-[10px] text-zinc-500">Browse a catalog, Git URL, or local folder</p></div><button onClick={() => setInstallOpen(false)} className="text-zinc-400"><X className="h-4 w-4" /></button></div>
      <div className="flex gap-1 border-b border-zinc-800 px-4 py-2"><button onClick={() => setInstallMode('source')} className={`rounded px-2.5 py-1 text-xs ${installMode==='source'?'bg-zinc-800':'text-zinc-400'}`}>Git or folder</button><button onClick={() => setInstallMode('catalog')} className={`rounded px-2.5 py-1 text-xs ${installMode==='catalog'?'bg-zinc-800':'text-zinc-400'}`}>Catalog</button></div>
      {installMode === 'source' ? <div className="space-y-3 p-4"><div className="flex gap-2"><input autoFocus value={source} onChange={(event) => setSource(event.target.value)} onKeyDown={(event) => { if (event.key === 'Enter') void install(); }} placeholder="https://github.com/team/agent-skills.git" className="min-w-0 flex-1 rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs" /><button onClick={async () => { const folder = await window.pocketpilot?.pickFolder(); if (folder) setSource(folder); }} className="shrink-0 rounded border border-zinc-700 px-2.5 text-xs text-zinc-300 hover:bg-zinc-800">Browse folder</button></div><PackageNotice /></div> : <div className="space-y-3 p-4"><div className="flex gap-2"><input value={catalogUrl} onChange={(event) => setCatalogUrl(event.target.value)} onKeyDown={(event) => { if (event.key === 'Enter') void loadCatalog(); }} placeholder="https://example.org/pocketpilot-catalog.json" className="min-w-0 flex-1 rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs" /><button onClick={() => void loadCatalog()} disabled={busy || !catalogUrl.trim()} className="rounded border border-zinc-700 px-3 text-xs disabled:opacity-40">Browse</button></div><div className="max-h-56 space-y-2 overflow-auto">{catalog.map((entry) => <div key={entry.id} className="flex items-center justify-between rounded border border-zinc-800 bg-zinc-950 p-3"><div className="min-w-0"><p className="text-xs font-medium">{entry.name} <span className="text-zinc-500">{entry.version}</span></p><p className="mt-1 truncate text-[10px] text-zinc-500">{entry.description}</p></div><button onClick={async () => { setSource(entry.source); setInstallMode('source'); }} className="ml-3 rounded bg-indigo-600 px-2.5 py-1 text-[10px]">Select</button></div>)}</div><PackageNotice /></div>}
      <div className="flex justify-end gap-2 border-t border-zinc-800 px-4 py-3"><button onClick={() => setInstallOpen(false)} className="rounded px-3 py-1.5 text-xs text-zinc-400">Cancel</button><button onClick={() => void install()} disabled={busy || !source.trim()} className="rounded bg-indigo-600 px-3 py-1.5 text-xs disabled:opacity-40">{busy ? 'Installing…' : 'Install selected package'}</button></div>
    </div></div>}
    {skillEditor && <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4"><div className="flex max-h-[90vh] w-full max-w-2xl flex-col rounded-lg border border-zinc-700 bg-zinc-900 shadow-xl"><div className="flex items-center justify-between border-b border-zinc-800 px-4 py-3"><h2 className="text-sm font-semibold">{skillEditor.overwrite ? 'Edit skill' : 'Create skill'}</h2><button onClick={() => setSkillEditor(null)} className="text-zinc-400"><X className="h-4 w-4" /></button></div><div className="grid gap-3 overflow-y-auto p-4 sm:grid-cols-2"><label className="text-xs text-zinc-400">Name<input value={skillEditor.name} onChange={(event) => setSkillEditor({ ...skillEditor, name: event.target.value })} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-white" /></label><label className="text-xs text-zinc-400">Description<input value={skillEditor.description} onChange={(event) => setSkillEditor({ ...skillEditor, description: event.target.value })} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white" /></label><label className="text-xs text-zinc-400">Provider<select value={skillEditor.provider} onChange={(event) => setSkillEditor({ ...skillEditor, provider: event.target.value })} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white"><option value="both">Claude Code and Codex</option><option value="claude">Claude Code</option><option value="codex">Codex</option></select></label><label className="text-xs text-zinc-400">Scope<select value={skillEditor.scope} onChange={(event) => setSkillEditor({ ...skillEditor, scope: event.target.value })} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white"><option value="workspace" disabled={!workspacePath}>Current workspace</option><option value="user">User</option></select></label><label className="text-xs text-zinc-400 sm:col-span-2">Instructions<textarea rows={14} value={skillEditor.content} onChange={(event) => setSkillEditor({ ...skillEditor, content: event.target.value })} placeholder="Write the reusable instructions for this skill" className="mt-1 block w-full resize-y rounded border border-zinc-700 bg-zinc-950 p-3 font-mono text-xs leading-5 text-zinc-200" /></label></div><div className="flex justify-end gap-2 border-t border-zinc-800 px-4 py-3"><button onClick={() => setSkillEditor(null)} className="rounded px-3 py-1.5 text-xs text-zinc-400">Cancel</button><button onClick={() => void saveSkill()} disabled={busy || !skillEditor.name.trim() || !skillEditor.content.trim()} className="rounded bg-indigo-600 px-3 py-1.5 text-xs disabled:opacity-40">Save skill</button></div></div></div>}
  </div>;
}

function Tab({ active, icon, label, onClick }: { active: boolean; icon: React.ReactNode; label: string; onClick: () => void }) { return <button onClick={onClick} className={`inline-flex items-center gap-1.5 rounded px-3 py-1.5 text-xs ${active ? 'bg-zinc-800 text-white' : 'text-zinc-400 hover:bg-zinc-900 hover:text-zinc-200'}`}>{icon}{label}</button>; }
function Empty({ icon, title, body, action }: { icon: React.ReactNode; title: string; body: string; action?: React.ReactNode }) { return <div className="rounded-lg border border-dashed border-zinc-800 p-10 text-center"><span className="mx-auto inline-flex rounded-lg bg-zinc-900 p-3 text-zinc-500">{icon}</span><h2 className="mt-3 text-sm font-semibold">{title}</h2><p className="mx-auto mt-2 max-w-md text-xs leading-5 text-zinc-500">{body}</p>{action && <div className="mt-4">{action}</div>}</div>; }
function PackageNotice() { return <div className="rounded border border-amber-500/20 bg-amber-500/5 p-3 text-[11px] leading-5 text-amber-100/70">Packages are installed as data only. PocketPilot reads bundled SKILL.md files and does not execute package code. New packages stay disabled until you inspect their manifest and bundled skills.</div>; }

function PluginList({ plugins, onInstall, onRefresh, onUpdate }: { plugins: AgentPluginManifestDto[]; onInstall: () => void; onRefresh: () => Promise<void>; onUpdate: (plugin: AgentPluginManifestDto) => void }) {
  if (!plugins.length) return <Empty icon={<Boxes />} title="No plugins installed" body="Install a PocketPilot package from an HTTPS Git URL or a local folder. Packages are inspected before activation and do not execute plugin code." action={<button onClick={onInstall} className="rounded bg-indigo-600 px-3 py-2 text-xs">Install a package</button>} />;
  return <div className="mx-auto grid max-w-4xl gap-3 md:grid-cols-2">{plugins.map((plugin) => <article key={plugin.id} className="rounded-lg border border-zinc-800 bg-zinc-900/50 p-4">
    <div className="flex items-start justify-between gap-3"><div className="min-w-0"><h2 className="truncate text-sm font-semibold">{plugin.name}<span className="ml-2 text-[10px] font-normal text-zinc-500">v{plugin.version}</span></h2><p className="mt-1 text-xs leading-5 text-zinc-400">{plugin.description || 'Agent package'}</p></div><button role="switch" aria-checked={plugin.enabled} title={plugin.enabled ? 'Disable plugin' : 'Enable plugin'} onClick={async () => { await window.pocketpilot?.call('plugins.setEnabled', { id: plugin.id, enabled: !plugin.enabled }); await onRefresh(); }} className={`h-5 w-9 rounded-full p-0.5 ${plugin.enabled ? 'bg-emerald-600' : 'bg-zinc-700'}`}><span className={`block h-4 w-4 rounded-full bg-white transition-transform ${plugin.enabled ? 'translate-x-4' : ''}`} /></button></div>
    <div className="mt-4 flex flex-wrap gap-1">{plugin.providers.map((provider) => <span key={provider} className="rounded bg-zinc-800 px-2 py-0.5 text-[10px]">{provider}</span>)}<span className="rounded bg-zinc-800 px-2 py-0.5 text-[10px] text-zinc-400">{plugin.skills.length} skills</span>{plugin.capabilities.map((capability) => <span key={capability} className="rounded border border-amber-500/20 bg-amber-500/5 px-2 py-0.5 text-[10px] text-amber-200">capability: {capability}</span>)}</div><p className="mt-3 truncate border-t border-zinc-800 pt-2 text-[10px] text-zinc-500">{plugin.source}</p>
    <div className="mt-2 flex justify-end gap-1"><button onClick={() => onUpdate(plugin)} className="inline-flex items-center gap-1 rounded px-2 py-1 text-[11px] text-zinc-400 hover:bg-zinc-800"><RefreshCw className="h-3 w-3" /> Update</button><button onClick={async () => { if (confirm(`Uninstall ${plugin.name}?`)) { await window.pocketpilot?.call('plugins.uninstall', { id: plugin.id }); await onRefresh(); } }} className="inline-flex items-center gap-1 rounded px-2 py-1 text-[11px] text-zinc-500 hover:bg-rose-500/10 hover:text-rose-300"><Trash2 className="h-3 w-3" /> Uninstall</button></div>
  </article>)}</div>;
}

function SkillList({ skills, selected, onSelect, onCreate, onEdit }: { skills: AgentSkillDto[]; selected: AgentSkillDto | null; onSelect: (skill: AgentSkillDto) => void; onCreate: () => void; onEdit: (skill: AgentSkillDto) => void }) {
  if (!skills.length) return <Empty icon={<BookOpen />} title="No skills found" body="Skills are discovered from enabled plugin packages, your user skill folders, and the selected workspace." action={<button onClick={onCreate} className="rounded bg-indigo-600 px-3 py-2 text-xs">Create a skill</button>} />;
  const groups = skills.reduce<Record<string, AgentSkillDto[]>>((all, skill) => { (all[skill.scope] ??= []).push(skill); return all; }, {});
  return <div className="mx-auto grid max-w-5xl gap-4 lg:grid-cols-[280px_1fr]"><aside className="space-y-4"><button onClick={onCreate} className="inline-flex items-center gap-1 rounded bg-indigo-600 px-2.5 py-1.5 text-xs"><Plus className="h-3 w-3" />New skill</button>{Object.entries(groups).map(([scope, list]) => <section key={scope}><h2 className="mb-1 px-2 text-[10px] font-semibold uppercase tracking-wider text-zinc-500">{scope} · {list.length}</h2>{list.map((skill) => <button key={skill.path} onClick={() => onSelect(skill)} className={`mb-0.5 w-full rounded px-2.5 py-2 text-left ${selected?.path === skill.path ? 'bg-zinc-800 text-white' : 'text-zinc-300 hover:bg-zinc-900'}`}><span className="block text-xs font-medium">{skill.name}</span><span className="mt-1 block truncate text-[10px] text-zinc-500">{skill.description}</span></button>)}</section>)}</aside><section className="flex min-h-64 min-w-0 flex-col rounded-lg border border-zinc-800 bg-zinc-900/50 p-4">{selected ? <><div className="flex justify-between"><div><h2 className="text-sm font-semibold">{selected.name}</h2><p className="my-2 break-all text-[10px] text-zinc-500">{selected.path}</p><div className="flex gap-1">{selected.providers.map((provider) => <span key={provider} className="rounded bg-zinc-800 px-2 py-0.5 text-[10px]">{provider}</span>)}</div></div>{selected.scope !== 'plugin' && <button onClick={() => onEdit(selected)} className="h-fit rounded px-2 py-1 text-[10px] text-zinc-400 hover:bg-zinc-800">Edit</button>}</div><pre className="mt-4 min-h-0 flex-1 overflow-auto whitespace-pre-wrap rounded bg-zinc-950 p-3 font-mono text-[11px] leading-5 text-zinc-300">{selected.content}</pre></> : <p className="text-xs text-zinc-500">Choose a skill to inspect its source and provider scope.</p>}</section></div>;
}

function WorkflowEditor(props: { title: string; name: string; description: string; steps: WorkflowStepDto[]; providers: string[]; busy: boolean; onName: (value: string) => void; onDescription: (value: string) => void; onSave: () => void; onCancel: () => void; onSteps: (fn: (old: WorkflowStepDto[]) => WorkflowStepDto[]) => void; onUpdateStep: (index: number, change: Partial<WorkflowStepDto>) => void }) {
  const { title, name, description, steps, providers, busy, onName, onDescription, onSave, onCancel, onSteps, onUpdateStep } = props;
  return <><div className="mb-4 flex items-center justify-between"><div><button onClick={onCancel} className="text-xs text-zinc-500 hover:text-white">← Workflows</button><h2 className="mt-2 text-sm font-semibold">{title}</h2></div><button onClick={onSave} disabled={busy || !name.trim() || !steps.length} className="inline-flex items-center gap-1 rounded bg-indigo-600 px-3 py-1.5 text-xs disabled:opacity-40"><Save className="h-3.5 w-3.5" /> Save</button></div>
    <div className="space-y-3 rounded-lg border border-zinc-800 bg-zinc-900/40 p-4"><label className="block text-xs text-zinc-400">Name<input value={name} onChange={(event) => onName(event.target.value)} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-white" /></label><label className="block text-xs text-zinc-400">Description<input value={description} onChange={(event) => onDescription(event.target.value)} className="mt-1 block w-full rounded border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white" /></label>
      <div className="pt-2"><div className="mb-2 flex items-center justify-between"><h3 className="text-xs font-semibold">Steps · run in order</h3><div className="flex gap-1"><button onClick={() => onSteps((old) => [...old, newStep('agent')])} className="rounded bg-zinc-800 px-2 py-1 text-[10px]">+ Agent step</button><button onClick={() => onSteps((old) => [...old, newStep('approval')])} className="rounded bg-zinc-800 px-2 py-1 text-[10px]">+ Approval gate</button></div></div>
      {steps.map((step, index) => <div key={step.id} className="mb-2 rounded border border-zinc-800 bg-zinc-950 p-3"><div className="mb-2 flex items-center gap-2"><span className="rounded bg-zinc-800 px-2 py-1 text-[10px] text-zinc-400">{index + 1} · {step.kind}</span><input value={step.name} onChange={(event) => onUpdateStep(index, { name: event.target.value })} className="min-w-0 flex-1 rounded border border-zinc-800 bg-zinc-900 px-2 py-1 text-xs" />{step.kind === 'agent' && <select aria-label="Provider" value={step.provider ?? ''} onChange={(event) => onUpdateStep(index, { provider: event.target.value || null })} className="rounded border border-zinc-800 bg-zinc-900 px-2 py-1 text-[10px]"><option value="">Default agent</option>{providers.map((provider) => <option key={provider}>{provider}</option>)}</select>}<button disabled={!index} onClick={() => onSteps((old) => { const next = [...old]; [next[index - 1], next[index]] = [next[index], next[index - 1]]; return next; })} title="Move up" className="text-zinc-500 disabled:opacity-20"><ArrowUp className="h-3 w-3" /></button><button disabled={index === steps.length - 1} onClick={() => onSteps((old) => { const next = [...old]; [next[index + 1], next[index]] = [next[index], next[index + 1]]; return next; })} title="Move down" className="text-zinc-500 disabled:opacity-20"><ArrowDown className="h-3 w-3" /></button><button onClick={() => onSteps((old) => old.filter((_, i) => i !== index))} title="Remove step" className="text-zinc-500 hover:text-rose-300"><X className="h-3 w-3" /></button></div>{step.kind === 'agent' ? <textarea value={step.prompt ?? ''} onChange={(event) => onUpdateStep(index, { prompt: event.target.value })} rows={3} placeholder="Describe the work for this agent step" className="w-full resize-y rounded border border-zinc-800 bg-zinc-900 p-2 font-mono text-xs leading-5" /> : <p className="text-[11px] text-zinc-500">The run pauses until you approve this gate.</p>}</div>)}</div>
    </div></>;
}

function WorkflowList(props: { workflows: WorkflowDefinitionDto[]; runs: WorkflowRunDto[]; busy: boolean; onCreate: () => void; onEdit: (workflow: WorkflowDefinitionDto) => void; onRun: (workflow: WorkflowDefinitionDto) => void; onResume: (run: WorkflowRunDto) => void; onCancel: (run: WorkflowRunDto) => void; onDelete: (workflow: WorkflowDefinitionDto) => void }) {
  const { workflows, runs, busy, onCreate, onEdit, onRun, onResume, onCancel, onDelete } = props;
  if (!workflows.length) return <Empty icon={<Workflow />} title="No workflows yet" body="Build a durable multi step workflow from agent tasks and approval gates." action={<button onClick={onCreate} className="rounded bg-indigo-600 px-3 py-2 text-xs">Create workflow</button>} />;
  return <div className="grid gap-3 md:grid-cols-2">{workflows.map((workflow) => <article key={workflow.id} className="rounded-lg border border-zinc-800 bg-zinc-900/50 p-4"><div className="flex justify-between"><div><h2 className="text-sm font-semibold">{workflow.name}<span className="ml-2 text-[10px] font-normal text-zinc-600">v{workflow.version}</span></h2><p className="mt-1 text-xs text-zinc-400">{workflow.description || 'No description'}</p></div><button onClick={() => onEdit(workflow)} className="h-fit rounded px-2 py-1 text-[10px] text-zinc-400 hover:bg-zinc-800">Edit</button></div><p className="mt-3 text-[10px] text-zinc-500">{workflow.steps.length} steps · {workflow.workspacePath ? 'Workspace' : 'Global'}</p><div className="mt-3 flex gap-2"><button disabled={busy} onClick={() => onRun(workflow)} className="inline-flex items-center gap-1 rounded bg-emerald-700 px-2.5 py-1.5 text-xs"><CirclePlay className="h-3.5 w-3.5" /> Run</button><button onClick={() => onDelete(workflow)} className="rounded p-1.5 text-zinc-500 hover:bg-rose-500/10 hover:text-rose-300"><Trash2 className="h-3.5 w-3.5" /></button></div>{runs.filter((run) => run.workflowId === workflow.id).slice(0, 3).map((run) => <div key={run.id} className="mt-3 rounded border border-zinc-800 px-2.5 py-2"><div className="flex items-center justify-between text-[10px]"><span className="inline-flex items-center gap-1 text-zinc-300"><Activity className="h-3 w-3" />{run.status}</span>{run.status === 'WaitingApproval' && <button onClick={() => onResume(run)} className="inline-flex items-center gap-1 rounded bg-amber-500/20 px-2 py-1 text-amber-200"><Check className="h-3 w-3" />Approve</button>}{run.status === 'Running' && <button onClick={() => onCancel(run)} className="rounded px-2 py-1 text-rose-300">Cancel</button>}</div><div className="mt-1 flex gap-1">{run.stepStatuses.map((state, i) => <span key={i} title={`Step ${i + 1}: ${state}`} className={`h-1.5 flex-1 rounded ${state === 'Completed' || state === 'Approved' ? 'bg-emerald-500' : state === 'Running' ? 'bg-indigo-400' : state === 'Failed' ? 'bg-rose-500' : state === 'Pending' ? 'bg-zinc-700' : 'bg-amber-500'}`} />)}</div>{run.error && <p className="mt-1 truncate text-[10px] text-rose-300">{run.error}</p>}</div>)}</article>)}</div>;
}
