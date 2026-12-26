import { useCallback, useEffect, useState } from 'react';
import { Bot, Pencil, Send } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { VillageDispatchResultDto, VillageDistrictDto, VillageStateDto } from '../types';
import { formatProviderName } from '../utils/providers';

const roles = ['Explorer', 'Architect', 'Implementer', 'Tester', 'Reviewer', 'Integrator'] as const;
type SpecialistRole = typeof roles[number];

export function specialistRole(district: Pick<VillageDistrictDto, 'role' | 'category'>): SpecialistRole {
  const explicit = roles.find((role) => role.toLowerCase() === district.role.trim().toLowerCase());
  if (explicit) return explicit;
  switch (district.category.toLowerCase()) {
    case 'architecture': return 'Architect';
    case 'testing': return 'Tester';
    case 'security': return 'Reviewer';
    case 'devops': return 'Integrator';
    default: return 'Implementer';
  }
}

/** The registry and Village visualization share the same persisted specialist charters. */
export function SpecialistRegistry() {
  const { workspaces, sessions, activeSessionId, status, refreshAll, selectSession } = useRuntimeStore();
  const workspacePath = sessions.find((session) => session.id === activeSessionId)?.cwd ?? workspaces[0]?.rootPath ?? '';
  const [districts, setDistricts] = useState<VillageDistrictDto[]>([]);
  const [selected, setSelected] = useState('');
  const [editing, setEditing] = useState(false);
  const [role, setRole] = useState<SpecialistRole>('Implementer');
  const [provider, setProvider] = useState('');
  const [charter, setCharter] = useState('');
  const [prompt, setPrompt] = useState('');
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');

  const load = useCallback(async () => {
    if (!workspacePath || !window.pocketpilot) { setDistricts([]); return; }
    try {
      const state = await window.pocketpilot.call<VillageStateDto>('village.get', { workspacePath });
      setDistricts(state.districts);
      setSelected((previous) => state.districts.some((item) => item.id === previous) ? previous : state.districts[0]?.id ?? '');
    } catch (error) { setNotice(String(error)); }
  }, [workspacePath]);

  useEffect(() => { void load(); }, [load]);
  const district = districts.find((item) => item.id === selected);
  const edit = () => {
    if (!district) return;
    setRole(specialistRole(district));
    setProvider(district.provider);
    setCharter(district.systemPrompt);
    setEditing(true);
    setNotice('');
  };
  const save = async () => {
    if (!district || !window.pocketpilot) return;
    setBusy(true);
    try {
      await window.pocketpilot.call('village.district.upsert', {
        id: district.id, slug: district.slug, name: district.name, role, category: district.category,
        provider, systemPrompt: charter.trim(), keywords: district.keywords,
        gridX: district.gridX, gridY: district.gridY, isTownHall: district.isTownHall,
      });
      setEditing(false);
      setNotice('Specialist saved.');
      await load();
    } catch (error) { setNotice(String(error)); }
    finally { setBusy(false); }
  };
  const dispatch = async () => {
    if (!district || !prompt.trim() || !window.pocketpilot) return;
    setBusy(true);
    try {
      const result = await window.pocketpilot.call<VillageDispatchResultDto>('village.dispatch', {
        workspacePath, prompt: prompt.trim(), districtIdOrSlug: district.id, autoRoute: false,
      });
      setPrompt('');
      setNotice('Specialist started.');
      await refreshAll();
      await selectSession(result.session.id);
    } catch (error) { setNotice(String(error)); }
    finally { setBusy(false); }
  };

  return (
    <section className="space-y-3 rounded-xl border border-zinc-800 bg-zinc-900/50 p-4">
      <div className="flex items-center gap-2 text-sm font-medium text-zinc-100"><Bot className="h-4 w-4 text-indigo-400" /> Specialist registry</div>
      <p className="text-xs text-zinc-400">Specialists share their roles and charters with the optional Village view.</p>
      {!workspacePath && <p className="text-xs text-zinc-400">Open a workspace to view specialists.</p>}
      {districts.length > 0 && <div className="grid gap-2 sm:grid-cols-2">
        {districts.map((item) => <button key={item.id} type="button" onClick={() => { setSelected(item.id); setEditing(false); setNotice(''); }}
          className={`rounded-lg border p-2 text-left text-xs ${selected === item.id ? 'border-indigo-500 bg-indigo-950/40' : 'border-zinc-700 hover:border-zinc-500'}`}>
          <span className="block font-medium text-zinc-100">{specialistRole(item)} · {item.name}</span>
          <span className="text-zinc-400">{formatProviderName(item.provider)} · {item.status}</span>
        </button>)}
      </div>}
      {district && (editing ? <div className="space-y-2 text-xs">
        <label className="block text-zinc-300">Role<select value={role} onChange={(e) => setRole(e.target.value as SpecialistRole)} className="mt-1 block w-full rounded bg-zinc-800 p-2 text-zinc-100">{roles.map((value) => <option key={value}>{value}</option>)}</select></label>
        <label className="block text-zinc-300">Provider<select value={provider} onChange={(e) => setProvider(e.target.value)} className="mt-1 block w-full rounded bg-zinc-800 p-2 text-zinc-100">{[...new Set([provider, ...(status?.providers ?? [])])].filter(Boolean).map((value) => <option key={value} value={value}>{formatProviderName(value)}</option>)}</select></label>
        <label className="block text-zinc-300">Specialist charter<textarea value={charter} onChange={(e) => setCharter(e.target.value)} className="mt-1 block w-full rounded bg-zinc-800 p-2 text-zinc-100" rows={4} /></label>
        <button type="button" disabled={busy} onClick={() => void save()} className="rounded bg-indigo-600 px-3 py-1.5 text-white">Save</button>{' '}
        <button type="button" onClick={() => setEditing(false)} className="rounded bg-zinc-800 px-3 py-1.5 text-zinc-200">Cancel</button>
      </div> : <div className="space-y-2">
        <p className="whitespace-pre-wrap text-xs text-zinc-300">{district.systemPrompt || 'No charter configured.'}</p>
        <button type="button" onClick={edit} className="flex items-center gap-1 rounded bg-zinc-800 px-2 py-1 text-xs text-zinc-200"><Pencil className="h-3 w-3" /> Edit specialist</button>
        <textarea aria-label="Specialist task" value={prompt} onChange={(e) => setPrompt(e.target.value)} placeholder="Describe a task for this specialist" rows={3} className="w-full rounded bg-zinc-800 p-2 text-xs text-zinc-100" />
        <button type="button" disabled={busy || !prompt.trim()} onClick={() => void dispatch()} className="flex items-center gap-1 rounded bg-indigo-600 px-3 py-1.5 text-xs text-white disabled:opacity-50"><Send className="h-3 w-3" /> Start specialist</button>
      </div>)}
      {notice && <p role="status" className="text-xs text-amber-200">{notice}</p>}
    </section>
  );
}
