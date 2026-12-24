import { useCallback, useEffect, useState } from 'react';
import {
  Compass,
  Cpu,
  Database,
  Hammer,
  Landmark,
  MessageSquare,
  Palette,
  Plus,
  RefreshCw,
  Send,
  Shield,
  Sparkles,
  Swords,
  Trash2,
  Wrench,
} from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type {
  VillageDispatchResultDto,
  VillageDistrictDto,
  VillageRouteResultDto,
  VillageStateDto,
} from '../types';
import { formatProviderName } from '../utils/providers';

function DistrictIcon({ category, isTownHall }: { category: string; isTownHall: boolean }) {
  if (isTownHall) return <Landmark className="h-6 w-6 text-amber-300" />;
  switch (category.toLowerCase()) {
    case 'backend':
      return <Cpu className="h-5 w-5 text-orange-300" />;
    case 'frontend':
      return <Palette className="h-5 w-5 text-pink-300" />;
    case 'database':
      return <Database className="h-5 w-5 text-cyan-300" />;
    case 'testing':
      return <Swords className="h-5 w-5 text-emerald-300" />;
    case 'security':
      return <Shield className="h-5 w-5 text-rose-300" />;
    case 'devops':
      return <Wrench className="h-5 w-5 text-violet-300" />;
    default:
      return <Hammer className="h-5 w-5 text-indigo-300" />;
  }
}

function accentBorder(category: string, isTownHall: boolean, selected: boolean, working: boolean) {
  if (working) return 'border-emerald-400 shadow-[0_0_20px_rgba(16,185,129,0.35)] bg-emerald-950/35';
  if (selected) return 'border-amber-400 bg-amber-950/25 shadow-[0_0_18px_rgba(251,191,36,0.2)]';
  if (isTownHall) return 'border-amber-500/50 bg-amber-950/20 hover:border-amber-400/80';
  switch (category.toLowerCase()) {
    case 'backend':
      return 'border-orange-500/30 bg-zinc-900/80 hover:border-orange-400/60';
    case 'frontend':
      return 'border-pink-500/30 bg-zinc-900/80 hover:border-pink-400/60';
    case 'database':
      return 'border-cyan-500/30 bg-zinc-900/80 hover:border-cyan-400/60';
    case 'testing':
      return 'border-emerald-500/30 bg-zinc-900/80 hover:border-emerald-400/60';
    case 'security':
      return 'border-rose-500/30 bg-zinc-900/80 hover:border-rose-400/60';
    case 'devops':
      return 'border-violet-500/30 bg-zinc-900/80 hover:border-violet-400/60';
    default:
      return 'border-indigo-500/30 bg-zinc-900/80 hover:border-indigo-400/60';
  }
}

export function VillagePane() {
  const { workspaces, sessions, activeSessionId, status, selectSession, refreshAll } = useRuntimeStore();
  const activeSession = sessions.find((s) => s.id === activeSessionId);
  const workspacePath = activeSession?.cwd ?? workspaces[0]?.rootPath ?? '';
  const providers = status?.providers?.length ? status.providers : ['antigravity', 'claude', 'codex'];

  const [village, setVillage] = useState<VillageStateDto | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [commandPrompt, setCommandPrompt] = useState('');
  const [routePreview, setRoutePreview] = useState<VillageRouteResultDto | null>(null);
  const [dispatching, setDispatching] = useState(false);
  const [banner, setBanner] = useState<string | null>(null);

  // District editor / builder state
  const [editing, setEditing] = useState<boolean>(false);
  const [isNewDistrict, setIsNewDistrict] = useState<boolean>(false);
  const [formName, setFormName] = useState('');
  const [formSlug, setFormSlug] = useState('');
  const [formRole, setFormRole] = useState('');
  const [formCategory, setFormCategory] = useState('custom');
  const [formProvider, setFormProvider] = useState(providers[0] ?? 'antigravity');
  const [formKeywords, setFormKeywords] = useState('');
  const [formPrompt, setFormPrompt] = useState('');
  const [districtMission, setDistrictMission] = useState('');

  const loadVillage = useCallback(async () => {
    if (!workspacePath) return;
    try {
      const state = await window.pocketpilot?.call<VillageStateDto>('village.get', {
        workspacePath,
      });
      if (state) {
        setVillage(state);
        setSelectedId((prev) => prev ?? state.districts.find((d) => d.isTownHall)?.id ?? state.districts[0]?.id ?? null);
      }
    } catch (e) {
      setBanner(`Failed to load village: ${String(e)}`);
    }
  }, [workspacePath]);

  useEffect(() => {
    void loadVillage();
  }, [loadVillage]);

  // Live preview which district the Town Hall will route the command to
  useEffect(() => {
    if (!workspacePath || commandPrompt.trim().length < 3) {
      setRoutePreview(null);
      return;
    }
    const timer = window.setTimeout(() => {
      void window.pocketpilot
        ?.call<VillageRouteResultDto>('village.route', {
          workspacePath,
          prompt: commandPrompt.trim(),
        })
        .then((res) => setRoutePreview(res ?? null))
        .catch(() => setRoutePreview(null));
    }, 220);
    return () => window.clearTimeout(timer);
  }, [workspacePath, commandPrompt]);

  const selectedDistrict =
    village?.districts.find((d) => d.id === selectedId) ??
    village?.districts.find((d) => d.isTownHall) ??
    null;

  const openEditor = (d: VillageDistrictDto | null) => {
    if (d) {
      setIsNewDistrict(false);
      setFormName(d.name);
      setFormSlug(d.slug);
      setFormRole(d.role);
      setFormCategory(d.category);
      setFormProvider(d.provider);
      setFormKeywords(d.keywords.join(', '));
      setFormPrompt(d.systemPrompt);
    } else {
      setIsNewDistrict(true);
      setFormName('');
      setFormSlug('');
      setFormRole('');
      setFormCategory('custom');
      setFormProvider(providers[0] ?? 'antigravity');
      setFormKeywords('');
      setFormPrompt('');
    }
    setEditing(true);
  };

  const handleSaveDistrict = async () => {
    if (!formName.trim() || !formRole.trim()) return;
    const slug = (formSlug.trim() || formName.trim().toLowerCase().replace(/[^a-z0-9]+/g, '-')).replace(/^-|-$/g, '');
    const keywords = formKeywords
      .split(',')
      .map((k) => k.trim())
      .filter(Boolean);
    const existing = !isNewDistrict ? selectedDistrict : null;
    try {
      const saved = await window.pocketpilot?.call<VillageDistrictDto>('village.district.upsert', {
        id: existing?.id ?? null,
        slug,
        name: formName.trim(),
        role: formRole.trim(),
        category: formCategory.trim() || 'custom',
        provider: formProvider,
        systemPrompt: formPrompt.trim(),
        keywords,
        gridX: existing?.gridX ?? 1,
        gridY: existing?.gridY ?? 2,
        isTownHall: existing?.isTownHall ?? false,
      });
      setEditing(false);
      await loadVillage();
      if (saved) setSelectedId(saved.id);
      setBanner(`Saved ${formName.trim()}.`);
    } catch (e) {
      setBanner(`Could not save district: ${String(e)}`);
    }
  };

  const handleDeleteDistrict = async (d: VillageDistrictDto) => {
    if (d.isTownHall) return;
    try {
      await window.pocketpilot?.call<boolean>('village.district.delete', { districtId: d.id });
      setSelectedId(null);
      setEditing(false);
      await loadVillage();
      setBanner(`Removed ${d.name} from the Village.`);
    } catch (e) {
      setBanner(`Delete failed: ${String(e)}`);
    }
  };

  const handleDispatch = async (prompt: string, districtIdOrSlug?: string) => {
    if (!workspacePath || !prompt.trim() || dispatching) return;
    setDispatching(true);
    setBanner(null);
    try {
      const res = await window.pocketpilot?.call<VillageDispatchResultDto>('village.dispatch', {
        workspacePath,
        prompt: prompt.trim(),
        districtIdOrSlug: districtIdOrSlug ?? null,
        autoRoute: !districtIdOrSlug,
      });
      if (res) {
        setCommandPrompt('');
        setDistrictMission('');
        setBanner(`${res.routingReason} Active in session "${res.session.title}".`);
        await refreshAll();
        await loadVillage();
        await selectSession(res.session.id);
      }
    } catch (e) {
      setBanner(`Dispatch failed: ${String(e)}`);
    } finally {
      setDispatching(false);
    }
  };

  const workingCount = village?.districts.filter((d) => d.status === 'Working').length ?? 0;

  return (
    <div className="flex h-full flex-col bg-zinc-950 text-zinc-100">
      {/* Village Header */}
      <div className="flex items-center justify-between border-b border-zinc-800 bg-gradient-to-r from-amber-950/30 via-zinc-950 to-indigo-950/20 px-4 py-3">
        <div className="flex items-center gap-3">
          <div className="flex h-9 w-9 items-center justify-center rounded-lg border border-amber-500/40 bg-amber-500/15">
            <Landmark className="h-5 w-5 text-amber-300" />
          </div>
          <div>
            <div className="flex items-center gap-2">
              <h1 className="text-sm font-semibold tracking-tight text-zinc-100">
                Agent Village
              </h1>
              <span className="rounded-full border border-amber-500/40 bg-amber-500/15 px-2 py-0.5 text-[10px] font-semibold text-amber-200">
                Town Hall Lv.{village?.townHallLevel ?? 1}
              </span>
              <span className="rounded-full bg-zinc-800 px-2 py-0.5 text-[10px] text-zinc-300">
                {village?.totalMissions ?? 0} missions
              </span>
              {workingCount > 0 && (
                <span className="rounded-full bg-emerald-500/20 px-2 py-0.5 text-[10px] font-medium text-emerald-300">
                  {workingCount} active
                </span>
              )}
            </div>
            <p className="text-[11px] text-zinc-400">
              Town Hall automatically routes coding tasks to specialist districts — or summon any building directly.
            </p>
          </div>
        </div>

        <div className="flex items-center gap-2">
          <button
            onClick={() => openEditor(null)}
            className="inline-flex items-center gap-1 rounded-md border border-amber-500/40 bg-amber-500/15 px-2.5 py-1 text-xs font-medium text-amber-200 hover:bg-amber-500/25"
          >
            <Plus className="h-3.5 w-3.5" />
            Build District
          </button>
          <button
            onClick={() => void loadVillage()}
            title="Refresh Village"
            className="rounded-md border border-zinc-800 bg-zinc-900 p-1.5 text-zinc-400 hover:text-zinc-100"
          >
            <RefreshCw className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {!workspacePath ? (
        <div className="flex flex-1 items-center justify-center p-8 text-center">
          <div className="max-w-sm space-y-2 rounded-xl border border-dashed border-zinc-800 p-6">
            <Landmark className="mx-auto h-8 w-8 text-amber-400/70" />
            <p className="text-sm font-medium text-zinc-200">Open a workspace to enter your Village</p>
            <p className="text-xs text-zinc-500">
              Your Town Hall and specialist districts operate directly on your active project workspace.
            </p>
          </div>
        </div>
      ) : (
        <div className="flex flex-1 min-h-0">
          {/* Left/Center: Town Hall Command Bar + Interactive Village Map */}
          <div className="flex flex-1 flex-col min-w-0 overflow-y-auto p-4 space-y-4">
            {/* Town Hall Auto-Router Command Bar */}
            <div className="rounded-xl border border-amber-500/30 bg-zinc-900/70 p-3 space-y-2">
              <div className="flex items-center justify-between text-[11px]">
                <span className="flex items-center gap-1.5 font-medium text-amber-200">
                  <Compass className="h-3.5 w-3.5 text-amber-400" />
                  Town Hall Command Dispatch
                </span>
                {routePreview && (
                  <span className="flex items-center gap-1 rounded-full bg-indigo-500/15 px-2 py-0.5 text-[10px] text-indigo-200">
                    <Sparkles className="h-3 w-3 text-indigo-400" />
                    Routes to: <strong>{routePreview.primary.name}</strong> ({routePreview.primary.role})
                  </span>
                )}
              </div>
              <div className="flex gap-2">
                <input
                  value={commandPrompt}
                  onChange={(e) => setCommandPrompt(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' && !e.shiftKey) {
                      e.preventDefault();
                      void handleDispatch(commandPrompt);
                    }
                  }}
                  placeholder="Describe a coding task (e.g. 'Add SQLite migration', 'Fix login UI', 'Write xUnit tests', or '@forge ...')..."
                  className="flex-1 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-zinc-100 placeholder-zinc-500 focus:border-amber-500 focus:outline-none"
                />
                <button
                  onClick={() => void handleDispatch(commandPrompt)}
                  disabled={dispatching || !commandPrompt.trim()}
                  className="inline-flex items-center gap-1.5 rounded-lg bg-amber-600 px-3.5 py-2 text-xs font-medium text-white hover:bg-amber-500 disabled:opacity-40"
                >
                  <Send className="h-3.5 w-3.5" />
                  Dispatch
                </button>
              </div>
              {banner && (
                <p className="text-[11px] text-emerald-300">{banner}</p>
              )}
            </div>

            {/* Visual Clash-style Village Map Grid */}
            <div className="relative rounded-2xl border border-zinc-800 bg-[radial-gradient(ellipse_at_center,_rgba(251,191,36,0.08)_0%,_rgba(24,24,27,0.95)_60%,_rgba(9,9,11,1)_100%)] p-5">
              <div className="mb-3 flex items-center justify-between text-[11px] text-zinc-400">
                <span className="font-medium uppercase tracking-wider text-zinc-500">
                  Village Grounds · {workspacePath}
                </span>
                <span className="text-[10px] text-zinc-500">
                  Click any building to inspect, configure, or summon its specialist agent
                </span>
              </div>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
                {(village?.districts ?? []).map((d) => {
                  const isSelected = selectedDistrict?.id === d.id;
                  const isWorking = d.status === 'Working';
                  const isRoutedTarget = routePreview?.primary.id === d.id;

                  return (
                    <button
                      key={d.id}
                      onClick={() => {
                        setSelectedId(d.id);
                        setEditing(false);
                      }}
                      className={`group relative flex flex-col justify-between rounded-xl border p-3.5 text-left transition ${accentBorder(
                        d.category,
                        d.isTownHall,
                        isSelected,
                        isWorking,
                      )} ${isRoutedTarget ? 'ring-2 ring-indigo-400/70' : ''}`}
                    >
                      <div className="flex items-start justify-between gap-2">
                        <div className="flex items-center gap-2.5">
                          <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg border border-zinc-700/80 bg-zinc-950/90">
                            <DistrictIcon category={d.category} isTownHall={d.isTownHall} />
                          </div>
                          <div>
                            <div className="flex items-center gap-1.5">
                              <span className="text-xs font-semibold text-zinc-100">
                                {d.name}
                              </span>
                              <span className="rounded bg-amber-500/20 px-1.5 py-0.5 text-[9px] font-semibold text-amber-200">
                                Lv.{d.level}
                              </span>
                            </div>
                            <p className="text-[11px] text-zinc-400">{d.role}</p>
                          </div>
                        </div>

                        <span
                          className={`rounded-full px-1.5 py-0.5 text-[9px] font-medium ${
                            isWorking
                              ? 'animate-pulse bg-emerald-500/25 text-emerald-300'
                              : 'bg-zinc-800 text-zinc-400'
                          }`}
                        >
                          {d.status}
                        </span>
                      </div>

                      <div className="mt-3 flex flex-wrap gap-1">
                        {d.keywords.slice(0, 4).map((kw) => (
                          <span
                            key={kw}
                            className="rounded bg-zinc-950/80 px-1.5 py-0.5 text-[10px] text-zinc-400"
                          >
                            {kw}
                          </span>
                        ))}
                        {d.keywords.length > 4 && (
                          <span className="text-[10px] text-zinc-500">+{d.keywords.length - 4}</span>
                        )}
                      </div>

                      <div className="mt-3 flex items-center justify-between border-t border-zinc-800/70 pt-2 text-[10px] text-zinc-500">
                        <span className="font-mono">@{d.slug}</span>
                        <span>
                          {formatProviderName(d.provider)} · {d.missionsCompleted} missions
                        </span>
                      </div>
                    </button>
                  );
                })}
              </div>
            </div>
          </div>

          {/* Right Inspector Panel */}
          <div className="w-80 shrink-0 border-l border-zinc-800 bg-zinc-950/90 overflow-y-auto p-4">
            {editing ? (
              <div className="space-y-3">
                <div className="flex items-center justify-between">
                  <h2 className="text-xs font-semibold uppercase tracking-wider text-zinc-300">
                    {isNewDistrict ? 'Build New District' : `Edit ${selectedDistrict?.name}`}
                  </h2>
                  <button
                    onClick={() => setEditing(false)}
                    className="text-[11px] text-zinc-400 hover:text-zinc-200"
                  >
                    Cancel
                  </button>
                </div>

                <div className="space-y-2 text-xs">
                  <label className="block">
                    <span className="text-[11px] text-zinc-400">Building Name</span>
                    <input
                      value={formName}
                      onChange={(e) => setFormName(e.target.value)}
                      placeholder="e.g. Alchemy Lab"
                      className="mt-1 w-full rounded border border-zinc-800 bg-zinc-900 px-2.5 py-1.5 text-xs text-zinc-100 focus:border-amber-500 focus:outline-none"
                    />
                  </label>
                  <div className="grid grid-cols-2 gap-2">
                    <label className="block">
                      <span className="text-[11px] text-zinc-400">@Mention Slug</span>
                      <input
                        value={formSlug}
                        onChange={(e) => setFormSlug(e.target.value)}
                        placeholder="alchemy"
                        className="mt-1 w-full rounded border border-zinc-800 bg-zinc-900 px-2.5 py-1.5 text-xs text-zinc-100 focus:border-amber-500 focus:outline-none"
                      />
                    </label>
                    <label className="block">
                      <span className="text-[11px] text-zinc-400">Category</span>
                      <select
                        value={formCategory}
                        onChange={(e) => setFormCategory(e.target.value)}
                        className="mt-1 w-full rounded border border-zinc-800 bg-zinc-900 px-2 py-1.5 text-xs text-zinc-100"
                      >
                        <option value="architecture">Architecture</option>
                        <option value="backend">Backend</option>
                        <option value="frontend">Frontend</option>
                        <option value="database">Database</option>
                        <option value="testing">Testing</option>
                        <option value="security">Security</option>
                        <option value="devops">DevOps</option>
                        <option value="custom">Custom</option>
                      </select>
                    </label>
                  </div>
                  <label className="block">
                    <span className="text-[11px] text-zinc-400">Role Title</span>
                    <input
                      value={formRole}
                      onChange={(e) => setFormRole(e.target.value)}
                      placeholder="e.g. AI & ML Pipelines"
                      className="mt-1 w-full rounded border border-zinc-800 bg-zinc-900 px-2.5 py-1.5 text-xs text-zinc-100 focus:border-amber-500 focus:outline-none"
                    />
                  </label>
                  <label className="block">
                    <span className="text-[11px] text-zinc-400">Assigned Agent Provider</span>
                    <select
                      value={formProvider}
                      onChange={(e) => setFormProvider(e.target.value)}
                      className="mt-1 w-full rounded border border-zinc-800 bg-zinc-900 px-2 py-1.5 text-xs text-zinc-100"
                    >
                      {providers.map((p) => (
                        <option key={p} value={p}>
                          {formatProviderName(p)}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="block">
                    <span className="text-[11px] text-zinc-400">Routing Keywords (comma-separated)</span>
                    <input
                      value={formKeywords}
                      onChange={(e) => setFormKeywords(e.target.value)}
                      placeholder="ml, embeddings, prompt, eval"
                      className="mt-1 w-full rounded border border-zinc-800 bg-zinc-900 px-2.5 py-1.5 text-xs text-zinc-100 focus:border-amber-500 focus:outline-none"
                    />
                  </label>
                  <label className="block">
                    <span className="text-[11px] text-zinc-400">Specialist Charter (System Prompt)</span>
                    <textarea
                      rows={4}
                      value={formPrompt}
                      onChange={(e) => setFormPrompt(e.target.value)}
                      placeholder="Describe this district's responsibilities and coding standards..."
                      className="mt-1 w-full resize-none rounded border border-zinc-800 bg-zinc-900 px-2.5 py-1.5 text-xs text-zinc-100 focus:border-amber-500 focus:outline-none"
                    />
                  </label>
                  <button
                    onClick={() => void handleSaveDistrict()}
                    className="w-full rounded-md bg-amber-600 py-1.5 text-xs font-medium text-white hover:bg-amber-500"
                  >
                    Save District
                  </button>
                </div>
              </div>
            ) : selectedDistrict ? (
              <div className="space-y-4">
                <div className="flex items-start justify-between gap-2">
                  <div className="flex items-center gap-2.5">
                    <div className="flex h-10 w-10 items-center justify-center rounded-lg border border-zinc-700 bg-zinc-900">
                      <DistrictIcon
                        category={selectedDistrict.category}
                        isTownHall={selectedDistrict.isTownHall}
                      />
                    </div>
                    <div>
                      <h2 className="text-sm font-semibold text-zinc-100">
                        {selectedDistrict.name}
                      </h2>
                      <p className="text-[11px] text-zinc-400">
                        {selectedDistrict.role} · Lv.{selectedDistrict.level}
                      </p>
                    </div>
                  </div>
                  <div className="flex items-center gap-1">
                    <button
                      onClick={() => openEditor(selectedDistrict)}
                      className="rounded border border-zinc-800 px-2 py-1 text-[10px] text-zinc-300 hover:bg-zinc-800"
                    >
                      Edit
                    </button>
                    {!selectedDistrict.isTownHall && (
                      <button
                        onClick={() => void handleDeleteDistrict(selectedDistrict)}
                        title="Remove district"
                        className="rounded border border-zinc-800 p-1 text-zinc-500 hover:bg-rose-950/50 hover:text-rose-300"
                      >
                        <Trash2 className="h-3 w-3" />
                      </button>
                    )}
                  </div>
                </div>

                <div className="rounded-lg border border-zinc-800 bg-zinc-900/50 p-2.5 text-[11px] space-y-1.5">
                  <div className="flex justify-between">
                    <span className="text-zinc-500">Provider</span>
                    <span className="text-zinc-200">{formatProviderName(selectedDistrict.provider)}</span>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-zinc-500">Referral Tag</span>
                    <span className="font-mono text-amber-300">@{selectedDistrict.slug}</span>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-zinc-500">Missions Completed</span>
                    <span className="text-zinc-200">{selectedDistrict.missionsCompleted}</span>
                  </div>
                </div>

                <div>
                  <h3 className="text-[10px] font-semibold uppercase tracking-wider text-zinc-500">
                    Specialist Charter
                  </h3>
                  <p className="mt-1 text-xs leading-relaxed text-zinc-300">
                    {selectedDistrict.systemPrompt}
                  </p>
                </div>

                <div>
                  <h3 className="text-[10px] font-semibold uppercase tracking-wider text-zinc-500">
                    Auto-Referral Keywords
                  </h3>
                  <div className="mt-1.5 flex flex-wrap gap-1">
                    {selectedDistrict.keywords.map((kw) => (
                      <span
                        key={kw}
                        className="rounded border border-zinc-800 bg-zinc-900 px-1.5 py-0.5 text-[10px] text-zinc-300"
                      >
                        {kw}
                      </span>
                    ))}
                  </div>
                </div>

                {selectedDistrict.activeSessionId && (
                  <button
                    onClick={() => void selectSession(selectedDistrict.activeSessionId!)}
                    className="flex w-full items-center justify-center gap-1.5 rounded-md border border-indigo-500/40 bg-indigo-500/15 py-1.5 text-xs font-medium text-indigo-200 hover:bg-indigo-500/25"
                  >
                    <MessageSquare className="h-3.5 w-3.5" />
                    Open District Chat Session
                  </button>
                )}

                <div className="border-t border-zinc-800 pt-3 space-y-2">
                  <h3 className="text-[10px] font-semibold uppercase tracking-wider text-zinc-400">
                    Summon {selectedDistrict.name}
                  </h3>
                  <textarea
                    rows={3}
                    value={districtMission}
                    onChange={(e) => setDistrictMission(e.target.value)}
                    placeholder={`Assign a task directly to ${selectedDistrict.name}...`}
                    className="w-full resize-none rounded-lg border border-zinc-800 bg-zinc-900 px-2.5 py-2 text-xs text-zinc-100 placeholder-zinc-500 focus:border-amber-500 focus:outline-none"
                  />
                  <button
                    onClick={() => void handleDispatch(districtMission, selectedDistrict.id)}
                    disabled={dispatching || !districtMission.trim()}
                    className="flex w-full items-center justify-center gap-1.5 rounded-md bg-amber-600 py-1.5 text-xs font-medium text-white hover:bg-amber-500 disabled:opacity-40"
                  >
                    <Send className="h-3.5 w-3.5" />
                    Send to {selectedDistrict.name}
                  </button>
                </div>
              </div>
            ) : null}
          </div>
        </div>
      )}
    </div>
  );
}
