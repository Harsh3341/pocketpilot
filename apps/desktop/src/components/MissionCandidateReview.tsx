import { useEffect, useMemo, useState } from 'react';
import { MissionInlineReview } from './MissionInlineReview';
import { AlertTriangle, Check, FileDiff, RefreshCw, ShieldCheck } from 'lucide-react';
import type { GitFileDiffDto } from '../types';

type MissionReviewCheck = {
  id: string;
  candidateId: string;
  command: string;
  status: 'Passed' | 'Failed' | 'Skipped' | 'Unrun';
  exitCode?: number | null;
  recordedAt: string;
};

type MissionReviewCandidate = {
  workingDirectory?: string | null;
  status: string;
  createdAt: string;
  files: { path: string; status: string }[];
  error?: string | null;
};

type MissionReviewFile = { path: string; status: string; additions?: number | null; deletions?: number | null };
type MissionReviewAttempt = { number: number; changedFiles?: MissionReviewFile[] };

type MissionReview = {
  id: string;
  workspacePath: string;
  goal: string;
  status: string;
  events: { kind: string; status: string; message: string; createdAt: string }[];
  baseCommit?: string | null;
  integrationCandidate?: MissionReviewCandidate | null;
  currentCandidate?: { candidateId: string; executionTarget: string; commit?: string | null; diffHash: string } | null;
  tasks: { id: string; name: string; role: string; status: string; requiredChecks?: string[]; attempts?: MissionReviewAttempt[] }[];
  verificationChecks?: MissionReviewCheck[];
};

type PreparedCheckState = {
  command: string;
  status: MissionReviewCheck['status'];
  exitCode?: number | null;
  stale: boolean;
};

function detectLanguage(path: string): string {
  const extension = path.split('.').pop()?.toLowerCase();
  const languages: Record<string, string> = { ts: 'typescript', tsx: 'typescript', js: 'javascript', jsx: 'javascript', cs: 'csharp', json: 'json', md: 'markdown', py: 'python', css: 'css', html: 'html', yml: 'yaml', yaml: 'yaml', sh: 'shell' };
  return languages[extension ?? ''] ?? 'plaintext';
}

export function MissionCandidateReview({ missionId }: { missionId?: string } = {}) {
  const [missions, setMissions] = useState<MissionReview[]>([]);
  const [selectedMissionId, setSelectedMissionId] = useState('');
  const [diff, setDiff] = useState('');
  const [fileDiff, setFileDiff] = useState<GitFileDiffDto | null>(null);
  const [selectedFile, setSelectedFile] = useState('');
  const [sideBySide, setSideBySide] = useState(true);
  const [loading, setLoading] = useState(true);
  const [diffLoading, setDiffLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [refreshVersion, setRefreshVersion] = useState(0);
  const [approvalMessage, setApprovalMessage] = useState('');
  const [approvalPending, setApprovalPending] = useState(false);
  const [applyBusy, setApplyBusy] = useState(false);

  const readyMissions = useMemo(() => missions.filter((mission) =>
    (!missionId || mission.id === missionId) && mission.integrationCandidate?.status === 'Ready' && mission.integrationCandidate.workingDirectory,
  ), [missions, missionId]);
  const selected = readyMissions.find((mission) => mission.id === selectedMissionId) ?? readyMissions[0];
  const currentCandidateId = selected?.currentCandidate?.executionTarget === 'IntegrationCandidate'
    ? selected.currentCandidate.candidateId
    : null;
  const latestApplyAuthorization = selected?.events
    .filter((event) => event.kind === 'CandidateApplyAuthorization' || event.kind === 'CandidateApplyCompleted')
    .at(-1);

  const loadMissions = async () => {
    const bridge = window.pocketpilot;
    if (!bridge) {
      setError('PocketPilot runtime is unavailable. Mission candidates will appear after it reconnects.');
      setLoading(false);
      return;
    }
    setLoading(true);
    setDiff('');
    setFileDiff(null);
    try {
      const result = await bridge.call<MissionReview[]>('missions.list', {});
      setMissions(result);
      setRefreshVersion((version) => version + 1);
      setError(null);
      if (selectedMissionId && !result.some((mission) => mission.id === selectedMissionId && mission.integrationCandidate?.status === 'Ready'))
        setSelectedMissionId('');
    } catch (loadError) {
      setMissions([]);
      setDiff('');
      setFileDiff(null);
      setSelectedFile('');
      setError(loadError instanceof Error ? loadError.message : String(loadError));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { void loadMissions(); }, []);

  useEffect(() => {
    if (!approvalPending || !selected) return;
    const timer = window.setInterval(() => {
      const bridge = window.pocketpilot;
      if (!bridge) return;
      void bridge.call<MissionReview[]>('missions.list', {}).then((items) => {
        setMissions(items);
        const latest = items.find((item) => item.id === selected.id)?.events
          ?.filter((event) => event.kind === 'CandidateApplyAuthorization' || event.kind === 'CandidateReviewStale' || event.kind === 'CandidateReviewFailed')
          .at(-1);
        if (latest?.kind === 'CandidateApplyAuthorization' && latest.message === currentCandidateId) {
          setApprovalPending(false);
          setApprovalMessage(latest.status === 'Allow'
            ? 'Approved for one local apply of this exact candidate.'
            : 'Apply was not approved.');
        } else if (latest?.kind === 'CandidateReviewStale' || latest?.kind === 'CandidateReviewFailed') {
          setApprovalPending(false);
          setApprovalMessage(latest.message);
        }
      }).catch(() => undefined);
    }, 2500);
    return () => window.clearInterval(timer);
  }, [approvalPending, selected?.id, currentCandidateId]);

  useEffect(() => {
    if (!selected?.integrationCandidate?.workingDirectory) {
      setDiff('');
      setFileDiff(null);
      setSelectedFile('');
      return;
    }
    const bridge = window.pocketpilot;
    if (!bridge) {
      setDiff('');
      setFileDiff(null);
      return;
    }
    let cancelled = false;
    setDiff('');
    setFileDiff(null);
    setDiffLoading(true);
    setError(null);
    const selectedId = selected.id;
    const candidateFiles = selected.integrationCandidate.files;
    const nextPath = candidateFiles.some((file) => file.path === selectedFile) ? selectedFile : candidateFiles[0]?.path ?? '';
    setSelectedFile(nextPath);
    void bridge.call<string>('missions.diff', { missionId: selectedId }).then((candidateDiff) => {
      if (cancelled) return;
      setDiff(candidateDiff);
    }).catch((loadError: unknown) => {
      if (!cancelled) {
        setDiff('');
        setFileDiff(null);
        setError(loadError instanceof Error ? loadError.message : String(loadError));
      }
    }).finally(() => {
      if (!cancelled) setDiffLoading(false);
    });
    return () => { cancelled = true; };
  }, [selected?.id, selected?.integrationCandidate?.createdAt, selected?.integrationCandidate?.workingDirectory, currentCandidateId, selected?.currentCandidate?.diffHash, selected?.baseCommit, selected?.integrationCandidate?.files.map((file) => `${file.path}:${file.status}`).join('|'), refreshVersion]);

  useEffect(() => {
    const candidate = selected?.integrationCandidate;
    const directory = candidate?.workingDirectory;
    if (!directory || !candidate.files.some((file) => file.path === selectedFile) || !window.pocketpilot) {
      setFileDiff(null);
      return;
    }
    let cancelled = false;
    setFileDiff(null);
    void window.pocketpilot.call<GitFileDiffDto>('git.diff', { cwd: directory, relativePath: selectedFile, baseRef: selected?.baseCommit ?? undefined })
      .then((result) => { if (!cancelled) setFileDiff(result); })
      .catch((loadError: unknown) => { if (!cancelled) { setFileDiff(null); setError(loadError instanceof Error ? loadError.message : String(loadError)); } });
    return () => { cancelled = true; };
  }, [selected?.id, selected?.integrationCandidate?.workingDirectory, selected?.baseCommit, currentCandidateId, selectedFile, refreshVersion]);

  const preparedChecks = useMemo<PreparedCheckState[]>(() => {
    if (!selected) return [];
    const evidence = selected.verificationChecks ?? [];
    const commands = [...new Set(selected.tasks.flatMap((task) => task.requiredChecks ?? []))];
    return commands.map((command) => {
      const latest = evidence.filter((check) => check.command === command)
        .sort((left, right) => right.recordedAt.localeCompare(left.recordedAt))[0];
      const stale = Boolean(latest && (!currentCandidateId || latest.candidateId !== currentCandidateId));
      return { command, status: latest?.status ?? 'Unrun', exitCode: latest?.exitCode, stale };
    });
  }, [selected, currentCandidateId]);


  const counts = preparedChecks.reduce((summary, check) => {
    const state = check.stale ? 'stale' : check.status.toLowerCase();
    summary[state] = (summary[state] ?? 0) + 1;
    return summary;
  }, {} as Record<string, number>);
  const diffTruncated = diff.includes('[diff truncated]');
  const fileOwners = useMemo(() => {
    const owners = new Map<string, string[]>();
    for (const task of selected?.tasks ?? []) {
      for (const attempt of task.attempts ?? []) {
        for (const file of attempt.changedFiles ?? []) {
          const taskNames = owners.get(file.path) ?? [];
          if (!taskNames.includes(task.name)) taskNames.push(task.name);
          owners.set(file.path, taskNames);
        }
      }
    }
    return owners;
  }, [selected]);

  if (loading && missions.length === 0) {
    return <section aria-label="Mission candidate review" className="rounded-lg border border-zinc-800 bg-zinc-950 p-4 text-xs text-zinc-400">Loading mission candidates…</section>;
  }

  return (
    <section aria-label="Mission candidate review" className="mb-5 rounded-xl border border-indigo-400/20 bg-zinc-950">
      <header className="flex flex-wrap items-start justify-between gap-3 border-b border-zinc-800 px-4 py-3">
        <div className="min-w-0">
          <h2 className="flex items-center gap-2 text-xs font-semibold text-zinc-100"><ShieldCheck className="h-4 w-4 text-indigo-300" /> Mission candidate review</h2>
          <p className="mt-1 text-[10px] text-zinc-500">Review changes and check evidence against an isolated candidate before taking a separate approval action.</p>
        </div>
        <button type="button" onClick={() => void loadMissions()} disabled={loading} className="inline-flex items-center gap-1 rounded border border-zinc-800 px-2.5 py-1.5 text-[10px] text-zinc-300 hover:bg-zinc-900 disabled:opacity-50">
          <RefreshCw className={`h-3 w-3 ${loading ? 'animate-spin' : ''}`} /> Refresh missions
        </button>
      </header>

      {error && <p role="alert" className="mx-4 mt-3 rounded border border-rose-400/20 bg-rose-400/5 px-3 py-2 text-[10px] text-rose-200">{error}</p>}
      {readyMissions.length === 0 ? (
        <p className="px-4 py-5 text-xs text-zinc-500">No ready integration candidates yet. Complete the mission tasks, then build an isolated candidate from its task output.</p>
      ) : selected ? (
        <div className="grid gap-4 p-4 xl:grid-cols-[minmax(220px,0.7fr)_minmax(0,1.7fr)]">
          <div className="space-y-3">
            <label className="block text-[10px] font-medium text-zinc-400" htmlFor="mission-candidate-select">Candidate mission</label>
            <select id="mission-candidate-select" value={selected.id} onChange={(event) => setSelectedMissionId(event.target.value)} className="w-full rounded border border-zinc-800 bg-zinc-900 px-2 py-2 text-xs text-zinc-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-indigo-400">
              {readyMissions.map((mission) => <option key={mission.id} value={mission.id}>{mission.goal}</option>)}
            </select>
            <div className="rounded-lg border border-zinc-800 bg-zinc-900/60 p-3">
              <h3 className="text-xs font-semibold text-zinc-100">Goal and task checklist</h3>
              <p className="mt-1 break-words text-[11px] leading-relaxed text-zinc-300">{selected.goal}</p>
              <ul className="mt-3 space-y-1.5">
                {selected.tasks.map((task) => <li key={task.id} className="flex items-start gap-2 text-[10px]">
                  {task.status === 'Completed' ? <Check className="mt-0.5 h-3.5 w-3.5 shrink-0 text-emerald-300" /> : <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-amber-300" />}
                  <span className="min-w-0 flex-1 text-zinc-300">{task.name}<span className="ml-1 text-zinc-500">· {task.role}</span></span>
                  <span className="shrink-0 text-zinc-500">{task.status}</span>
                </li>)}
              </ul>
              <dl className="mt-3 space-y-1 border-t border-zinc-800 pt-2 text-[10px] text-zinc-500">
                <div className="flex justify-between gap-2"><dt>Base commit</dt><dd className="font-mono text-zinc-300">{selected.baseCommit ? selected.baseCommit.slice(0, 12) : 'Unavailable'}</dd></div>
                <div className="flex justify-between gap-2"><dt>Candidate</dt><dd className="font-mono text-zinc-300">{currentCandidateId ? `${currentCandidateId.slice(0, 16)}…` : 'Stale or unavailable'}</dd></div>
                <div className="flex justify-between gap-2"><dt>Candidate worktree</dt><dd className="max-w-[60%] truncate font-mono text-zinc-300">{selected.integrationCandidate?.workingDirectory}</dd></div>
              </dl>
            </div>

            <div className="rounded-lg border border-zinc-800 bg-zinc-900/60 p-3">
              <h3 className="text-xs font-semibold text-zinc-100">Prepared check summary</h3>
              <div className="mt-2 flex flex-wrap gap-1.5 text-[10px]">
                {(['passed', 'failed', 'skipped', 'unrun', 'stale'] as const).map((status) => <span key={status} className="rounded-full border border-zinc-800 px-2 py-0.5 text-zinc-400">{status} {counts[status] ?? 0}</span>)}
              </div>
              {preparedChecks.length === 0 ? <p className="mt-2 text-[10px] text-zinc-500">No checks were prepared for these tasks.</p> : <ul className="mt-2 space-y-1.5">
                {preparedChecks.map((check) => <li key={check.command} className="rounded border border-zinc-800 px-2 py-1.5 text-[10px]">
                  <code className="block break-all text-zinc-300">{check.command}</code>
                  <span className={`mt-1 inline-block rounded px-1.5 py-0.5 ${check.stale ? 'bg-amber-400/10 text-amber-200' : check.status === 'Passed' ? 'bg-emerald-400/10 text-emerald-200' : check.status === 'Failed' ? 'bg-rose-400/10 text-rose-200' : 'bg-zinc-800 text-zinc-400'}`}>
                    {check.stale ? 'Stale evidence' : check.status}{check.exitCode === null || check.exitCode === undefined ? '' : ` · exit ${check.exitCode}`}
                  </span>
                </li>)}
              </ul>}
              {(selected.verificationChecks?.some((check) => !preparedChecks.some((prepared) => prepared.command === check.command)) ?? false) && <p className="mt-2 text-[10px] text-zinc-500">Additional manually recorded evidence is available in the mission history. It is not counted as a prepared check.</p>}
              <button type="button" className="mt-3 rounded border border-indigo-400/40 px-3 py-1.5 text-[11px] text-indigo-200 disabled:opacity-40"
                disabled={!currentCandidateId || approvalPending || preparedChecks.length === 0 || preparedChecks.some(check => check.stale || check.status !== 'Passed')}
                onClick={() => {
                  if (!currentCandidateId || !window.pocketpilot) return;
                  void window.pocketpilot.call<boolean>('missions.candidate.approval', { missionId: selected.id, candidateId: currentCandidateId })
                    .then(accepted => {
                      setApprovalPending(true);
                      setApprovalMessage(accepted ? 'Review decision requested. Waiting for an authorized Allow decision.' : 'A review decision is already pending. Waiting for its result.');
                    })
                    .catch((cause: unknown) => setError(cause instanceof Error ? cause.message : String(cause)));
                }}>{approvalPending ? 'Waiting for approval…' : 'Request review approval'}</button>
              {approvalMessage && <p role="status" className="mt-2 text-[10px] text-zinc-400">{approvalMessage}</p>}
              <button type="button" className="mt-2 rounded border border-rose-400/40 px-3 py-1.5 text-[11px] text-rose-200 disabled:opacity-40"
                disabled={!currentCandidateId || applyBusy || approvalPending || preparedChecks.length === 0 || preparedChecks.some(check => check.stale || check.status !== 'Passed') ||
                  latestApplyAuthorization?.kind !== 'CandidateApplyAuthorization' || latestApplyAuthorization.status !== 'Allow' ||
                  latestApplyAuthorization.message !== currentCandidateId}
                title="Applies this exact approved candidate once into the local workspace."
                onClick={() => {
                  if (!currentCandidateId || !window.pocketpilot) return;
                  const destination = selected.workspacePath;
                  if (!window.confirm(`Apply this approved candidate to the mission workspace?\n\nDestination\n${destination}\n\nThis copies the reviewed candidate changes into the local workspace. The workspace must still match its pinned clean baseline. It does not create a commit, push, or open a pull request.`)) return;
                  setApplyBusy(true);
                  setError(null);
                  void window.pocketpilot.call<boolean>('missions.candidate.apply', { missionId: selected.id, candidateId: currentCandidateId })
                    .then(async () => {
                      setApprovalMessage('Candidate changes were applied to the local workspace.');
                      await loadMissions();
                    })
                    .catch((cause: unknown) => setError(cause instanceof Error ? cause.message : String(cause)))
                    .finally(() => setApplyBusy(false));
                }}>{applyBusy ? 'Applying…' : 'Apply approved candidate to workspace'}</button>
            </div>
          </div>

          <div className="min-w-0">
            <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
              <h3 className="flex items-center gap-1.5 text-xs font-semibold text-zinc-100"><FileDiff className="h-3.5 w-3.5 text-indigo-300" /> Base-to-candidate diff</h3>
              <span className="text-[10px] text-zinc-500">Bounded to 24,000 characters</span>
            </div>
            {diffTruncated && <p role="note" className="mb-2 rounded border border-amber-400/20 bg-amber-400/5 px-3 py-2 text-[10px] text-amber-200">The unified diff is truncated. Review the remaining candidate files before approving any change.</p>}
            {selected.integrationCandidate?.files.some((file) => file.status === 'A') && <p className="mb-2 rounded border border-indigo-400/20 bg-indigo-400/5 px-3 py-2 text-[10px] text-indigo-100">New files may not appear in the unified diff. Inspect each candidate path below, including added files.</p>}
            <pre aria-label="Unified mission candidate diff" className="max-h-[min(65vh,48rem)] min-h-36 overflow-auto whitespace-pre-wrap break-words rounded-lg border border-zinc-800 bg-black/30 p-3 font-mono text-[10px] leading-relaxed text-zinc-300">{diffLoading ? 'Loading candidate diff…' : diff || 'No tracked-file diff was returned for this candidate.'}</pre>
            {selected.integrationCandidate && selected.integrationCandidate.files.length > 0 && <div className="mt-3 overflow-hidden rounded-lg border border-zinc-800 bg-black/20">
              <div className="flex flex-wrap items-center justify-between gap-2 border-b border-zinc-800 px-3 py-2">
                <h4 className="text-[11px] font-semibold text-zinc-200">Candidate files</h4>
                <div className="flex items-center gap-2">
                  <label className="sr-only" htmlFor="candidate-file-select">Candidate file</label>
                  <select id="candidate-file-select" value={selectedFile} onChange={(event) => setSelectedFile(event.target.value)} className="max-w-[min(55vw,28rem)] rounded border border-zinc-800 bg-zinc-900 px-2 py-1 font-mono text-[10px] text-zinc-200">
                    {selected.integrationCandidate.files.map((file) => <option key={file.path} value={file.path}>{file.path} · {file.status}{fileOwners.has(file.path) ? ` · ${fileOwners.get(file.path)?.join(', ')}` : ''}</option>)}
                  </select>
                  <button type="button" onClick={() => setSideBySide((value) => !value)} className="rounded border border-zinc-800 px-2 py-1 text-[10px] text-zinc-300 hover:bg-zinc-900">{sideBySide ? 'Side by side' : 'Unified'}</button>
                </div>
              </div>
              {selectedFile ? <MissionInlineReview key={selected.id} missionId={selected.id} candidateId={currentCandidateId}
                file={selectedFile} diff={fileDiff} language={detectLanguage(selectedFile)} sideBySide={sideBySide}
                onSelectFile={setSelectedFile} /> : <p className="px-3 py-4 text-[10px] text-zinc-500">{diffLoading ? 'Loading candidate file…' : 'Select a candidate file to inspect its diff.'}</p>}
              <div className="border-t border-zinc-800 px-3 py-2 text-[10px] text-zinc-500">
                {selected.integrationCandidate.files.map((file) => <div key={file.path} className="flex flex-wrap justify-between gap-x-3 gap-y-1 py-0.5"><span className="break-all font-mono text-zinc-300">{file.path}</span><span>{fileOwners.get(file.path)?.join(', ') || 'No task ownership recorded'}</span></div>)}
              </div>
            </div>}
          </div>
        </div>
      ) : null}
    </section>
  );
}
