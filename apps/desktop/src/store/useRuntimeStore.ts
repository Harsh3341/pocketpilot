import { create } from 'zustand';
import type {
  ActivityEntry,
  AgentTaskMode,
  ApprovalDecision,
  ApprovalRuleDto,
  AwayModeStateDto,
  AwaySummaryDto,
  FileContentDto,
  FollowUpMode,
  GitFileDiffDto,
  GitStatusDto,
  PendingDecisionDto,
  PermissionMode,
  QuestionAnswerDto,
  QueuedTurnDto,
  ReviewCommentChip,
  RuntimeEvent,
  RuntimeStatusDto,
  SessionDto,
  SessionUsageDto,
  TaskPlanDto,
  TaskPlanItemDto,
  TurnDto,
  TurnModelOptionsDto,
  TurnUsageDto,
  WorkspaceDto,
  WorkspaceUsageDto,
} from '../types';

export type CenterTab = 'home' | 'chat' | 'missions' | 'plan' | 'review' | 'editor' | 'diff' | 'inbox' | 'agents' | 'village' | 'connections' | 'usage' | 'extensions';

interface RuntimeState {
  connected: boolean;
  ipcEndpoint: string;
  status: RuntimeStatusDto | null;
  workspaces: WorkspaceDto[];
  sessions: SessionDto[];
  activeSessionId: string | null;
  activeTab: CenterTab;
  turnsBySession: Record<string, TurnDto[]>;
  taskPlansBySession: Record<string, TaskPlanDto>;
  queuedTurnsBySession: Record<string, QueuedTurnDto[]>;
  modelOptionsBySession: Record<string, TurnModelOptionsDto>;
  streamingTextByTurn: Record<string, string>;
  liveUsageByTurn: Record<string, TurnUsageDto>;
  sessionUsage: SessionUsageDto | null;
  workspaceUsage: WorkspaceUsageDto | null;
  usageLoading: boolean;
  usageError: string | null;
  usageWorkspaceId: string | null;
  activities: ActivityEntry[];
  pendingDecisions: PendingDecisionDto[];
  approvalRules: ApprovalRuleDto[];
  awayMode: AwayModeStateDto;
  awaySummary: AwaySummaryDto | null;
  gitStatus: GitStatusDto | null;
  openFile: FileContentDto | null;
  openDiff: GitFileDiffDto | null;
  reviewComments: ReviewCommentChip[];
  showNewTaskModal: boolean;
  newTaskWorkspacePath: string | null;
  showSearchModal: boolean;
  errorBanner: string | null;

  setConnection: (connected: boolean, endpoint: string) => void;
  setActiveTab: (tab: CenterTab) => void;
  setShowNewTaskModal: (open: boolean) => void;
  openNewTaskModal: (workspacePath?: string) => void;
  setShowSearchModal: (open: boolean) => void;
  clearError: () => void;

  refreshAll: () => Promise<void>;
  selectSession: (sessionId: string) => Promise<void>;
  ensureWorkspace: (folderPath: string) => Promise<WorkspaceDto | null>;
  createSession: (provider: string, cwd: string, title?: string) => Promise<SessionDto | null>;
  deleteSession: (sessionId: string) => Promise<boolean>;
  updateSession: (sessionId: string, changes: { title?: string; provider?: string }) => Promise<void>;
  startTurn: (sessionId: string, prompt: string) => Promise<void>;
  enqueueTurn: (sessionId: string, prompt: string, mode?: FollowUpMode) => Promise<boolean>;
  setModelOptions: (sessionId: string, options: TurnModelOptionsDto) => void;
  cancelQueuedTurn: (sessionId: string, queuedTurnId: string) => Promise<void>;
  forkSession: (sessionId: string, title?: string) => Promise<SessionDto | null>;
  clearSessionContext: (sessionId: string) => Promise<void>;
  stopTurn: (sessionId: string) => Promise<void>;
  loadTaskPlan: (sessionId: string) => Promise<void>;
  saveTaskPlan: (sessionId: string, items: TaskPlanItemDto[]) => Promise<void>;
  resolveApproval: (decisionId: string, decision: ApprovalDecision, alwaysAllowInProject?: boolean) => Promise<void>;
  resolveQuestion: (decisionId: string, answers: QuestionAnswerDto[] | null) => Promise<void>;
  setSessionPermissionMode: (sessionId: string, mode: PermissionMode) => Promise<void>;
  setSessionTaskMode: (sessionId: string, mode: AgentTaskMode) => Promise<void>;
  refreshApprovalRules: () => Promise<void>;
  deleteApprovalRule: (ruleId: string) => Promise<void>;
  refreshGitStatus: (cwd: string) => Promise<void>;
  openWorkspaceFile: (cwd: string, relativePath: string) => Promise<void>;
  saveOpenFile: (cwd: string, content: string) => Promise<boolean>;
  closeOpenFile: () => void;
  openGitDiff: (cwd: string, relativePath: string, baseRef?: string, targetRef?: string, switchTab?: boolean) => Promise<void>;
  closeOpenDiff: () => void;
  addReviewComment: (chip: Omit<ReviewCommentChip, 'id'>) => void;
  removeReviewComment: (id: string) => void;
  clearReviewComments: () => void;
  toggleAwayMode: (enabled: boolean) => Promise<void>;
  loadAwaySummary: (clear?: boolean) => Promise<void>;
  dismissAwaySummary: () => void;
  loadSessionUsage: (sessionId: string) => Promise<void>;
  loadWorkspaceUsage: (workspaceId: string, days?: number) => Promise<void>;
  setUsageWorkspaceId: (workspaceId: string | null) => void;
  handleRuntimeEvent: (ev: RuntimeEvent) => void;
}

function bridge() {
  if (!window.pocketpilot) {
    throw new Error('PocketPilot Electron bridge is unavailable.');
  }
  return window.pocketpilot;
}

let sessionUsageRequest = 0;
let workspaceUsageRequest = 0;

const STREAMING_TEXT_FLUSH_INTERVAL_MS = 60;
const pendingStreamingTextByTurn = new Map<string, string>();
const streamingTextFlushTimers = new Map<string, ReturnType<typeof setTimeout>>();

function flushStreamingText(turnId: string): void {
  const timer = streamingTextFlushTimers.get(turnId);
  if (timer) clearTimeout(timer);
  streamingTextFlushTimers.delete(turnId);

  const pendingText = pendingStreamingTextByTurn.get(turnId);
  if (!pendingText) return;
  pendingStreamingTextByTurn.delete(turnId);

  useRuntimeStore.setState((state) => ({
    streamingTextByTurn: {
      ...state.streamingTextByTurn,
      [turnId]: (state.streamingTextByTurn[turnId] ?? '') + pendingText,
    },
  }));
}

export const useRuntimeStore = create<RuntimeState>((set, get) => ({
  connected: false,
  ipcEndpoint: '',
  status: null,
  workspaces: [],
  sessions: [],
  activeSessionId: null,
  activeTab: 'home',
  turnsBySession: {},
  taskPlansBySession: {},
  queuedTurnsBySession: {},
  modelOptionsBySession: {},
  streamingTextByTurn: {},
  liveUsageByTurn: {},
  sessionUsage: null,
  workspaceUsage: null,
  usageLoading: false,
  usageError: null,
  usageWorkspaceId: null,
  activities: [],
  pendingDecisions: [],
  approvalRules: [],
  awayMode: { enabled: false, enabledAt: null, queuedSummaryCount: 0 },
  awaySummary: null,
  gitStatus: null,
  openFile: null,
  openDiff: null,
  reviewComments: [],
  showNewTaskModal: false,
  newTaskWorkspacePath: null,
  showSearchModal: false,
  errorBanner: null,

  setConnection: (connected, endpoint) => {
    set({ connected, ipcEndpoint: endpoint });
    if (connected) {
      void get().refreshAll();
    }
  },

  setActiveTab: (tab) => set({ activeTab: tab }),
  setShowNewTaskModal: (open) => set({ showNewTaskModal: open }),
  openNewTaskModal: (workspacePath) => set({ showNewTaskModal: true, newTaskWorkspacePath: workspacePath ?? null }),
  setShowSearchModal: (open) => set({ showSearchModal: open }),
  clearError: () => set({ errorBanner: null }),

  refreshAll: async () => {
    try {
      const api = bridge();
      const [status, workspaces, sessions, pending, awayMode] = await Promise.all([
        api.call<RuntimeStatusDto>('runtime.status'),
        api.call<WorkspaceDto[]>('workspaces.list'),
        api.call<SessionDto[]>('sessions.list'),
        api.call<PendingDecisionDto[]>('decisions.list'),
        api.call<AwayModeStateDto>('away.get'),
      ]);

      const currentActive = get().activeSessionId;
      const nextActive =
        currentActive && sessions.some((s) => s.id === currentActive)
          ? currentActive
          : sessions[0]?.id ?? null;

      set({
        status,
        workspaces,
        sessions,
        pendingDecisions: pending,
        awayMode,
        activeSessionId: nextActive,
        errorBanner: null,
      });

      if (nextActive) {
        const activeSession = sessions.find((s) => s.id === nextActive);
        if (activeSession) {
          const turns = await api.call<TurnDto[]>('turns.list', { sessionId: activeSession.id, limit: 100 });
          const taskPlan = await api.call<TaskPlanDto>('plans.get', { sessionId: activeSession.id });
          set((state) => ({
            turnsBySession: { ...state.turnsBySession, [activeSession.id]: turns },
            taskPlansBySession: { ...state.taskPlansBySession, [activeSession.id]: taskPlan },
          }));
          void get().loadSessionUsage(activeSession.id);
          void get().refreshGitStatus(activeSession.cwd);
        }
      } else {
        set({ sessionUsage: null });
      }
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  selectSession: async (sessionId) => {
    set({ activeSessionId: sessionId, activeTab: 'chat', sessionUsage: null });
    const session = get().sessions.find((s) => s.id === sessionId);
    if (!session) return;
    try {
      const [turns, taskPlan] = await Promise.all([
        bridge().call<TurnDto[]>('turns.list', { sessionId, limit: 100 }),
        bridge().call<TaskPlanDto>('plans.get', { sessionId }),
      ]);
      set((state) => ({
        turnsBySession: { ...state.turnsBySession, [sessionId]: turns },
        taskPlansBySession: { ...state.taskPlansBySession, [sessionId]: taskPlan },
      }));
      void get().loadSessionUsage(sessionId);
      void get().refreshGitStatus(session.cwd);
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  ensureWorkspace: async (folderPath) => {
    try {
      const ws = await bridge().call<WorkspaceDto>('workspaces.ensure', { path: folderPath });
      set((state) => ({
        workspaces: state.workspaces.some((w) => w.id === ws.id)
          ? state.workspaces
          : [...state.workspaces, ws],
      }));
      return ws;
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
      return null;
    }
  },

  createSession: async (provider, cwd, title) => {
    try {
      await bridge().call<WorkspaceDto>('workspaces.ensure', { path: cwd });
      const session = await bridge().call<SessionDto>('sessions.create', {
        provider,
        cwd,
        title: title?.trim() || null,
      });
      await get().refreshAll();
      await get().selectSession(session.id);
      return session;
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
      return null;
    }
  },

  deleteSession: async (sessionId) => {
    try {
      const deleted = await bridge().call<boolean>('sessions.delete', { sessionId });
      if (!deleted) return false;

      let nextActive: string | null = null;
      set((state) => {
        const remaining = state.sessions.filter((s) => s.id !== sessionId);
        const { [sessionId]: _removedTurns, ...restTurns } = state.turnsBySession;
        const { [sessionId]: _removedQueue, ...restQueue } = state.queuedTurnsBySession;
        const { [sessionId]: _removedModelOptions, ...restModelOptions } = state.modelOptionsBySession;
        const { [sessionId]: _removedTaskPlan, ...restTaskPlans } = state.taskPlansBySession;
        nextActive =
          state.activeSessionId === sessionId
            ? remaining[0]?.id ?? null
            : state.activeSessionId;

        return {
          sessions: remaining,
          activeSessionId: nextActive,
          turnsBySession: restTurns,
          queuedTurnsBySession: restQueue,
          modelOptionsBySession: restModelOptions,
          taskPlansBySession: restTaskPlans,
          activities: state.activities.filter((a) => a.sessionId !== sessionId),
          pendingDecisions: state.pendingDecisions.filter((d) => d.sessionId !== sessionId),
          errorBanner: null,
        };
      });

      if (nextActive && nextActive !== sessionId) {
        await get().selectSession(nextActive);
      }
      return true;
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
      return false;
    }
  },

  updateSession: async (sessionId, changes) => {
    try {
      const session = await bridge().call<SessionDto>('sessions.update', { sessionId, ...changes });
      set((state) => ({ sessions: state.sessions.map((item) => item.id === sessionId ? session : item) }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  startTurn: async (sessionId, prompt) => {
    try {
      const turn = await bridge().call<TurnDto>('turns.start', {
        sessionId,
        prompt,
        announced: false,
      });
      set((state) => {
        const existing = state.turnsBySession[sessionId] ?? [];
        const hasTurn = existing.some((t) => t.id === turn.id);
        return {
          turnsBySession: {
            ...state.turnsBySession,
            [sessionId]: hasTurn ? existing : [...existing, turn],
          },
          errorBanner: null,
        };
      });
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  stopTurn: async (sessionId) => {
    try {
      await bridge().call('turns.stop', { sessionId });
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  loadTaskPlan: async (sessionId) => {
    try {
      const taskPlan = await bridge().call<TaskPlanDto>('plans.get', { sessionId });
      set((state) => ({ taskPlansBySession: { ...state.taskPlansBySession, [sessionId]: taskPlan } }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  saveTaskPlan: async (sessionId, items) => {
    try {
      const taskPlan = await bridge().call<TaskPlanDto>('plans.save', { sessionId, items });
      set((state) => ({ taskPlansBySession: { ...state.taskPlansBySession, [sessionId]: taskPlan } }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  enqueueTurn: async (sessionId, prompt, mode = 'Queue') => {
    try {
      const modelOptions = get().modelOptionsBySession[sessionId];
      await bridge().call<QueuedTurnDto | null>('turns.queue', { sessionId, prompt, mode, modelOptions });
      set({ errorBanner: null });
      return true;
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
      return false;
    }
  },

  setModelOptions: (sessionId, options) =>
    set((state) => ({ modelOptionsBySession: { ...state.modelOptionsBySession, [sessionId]: options } })),

  cancelQueuedTurn: async (sessionId, queuedTurnId) => {
    try {
      await bridge().call<boolean>('turns.queue.cancel', { sessionId, queuedTurnId });
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  forkSession: async (sessionId, title) => {
    try {
      const forked = await bridge().call<SessionDto>('sessions.fork', { sessionId, title });
      await get().refreshAll();
      await get().selectSession(forked.id);
      return forked;
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
      return null;
    }
  },

  clearSessionContext: async (sessionId) => {
    try {
      const updated = await bridge().call<SessionDto>('sessions.clear', { sessionId });
      set((state) => ({
        sessions: state.sessions.map((s) => (s.id === updated.id ? updated : s)),
        errorBanner: null,
      }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  resolveApproval: async (decisionId, decision, alwaysAllowInProject = false) => {
    try {
      await bridge().call('decisions.resolveApproval', {
        decisionId,
        decision,
        resolvedBy: 'Desktop IDE',
        alwaysAllowInProject,
      });
      set((state) => ({
        pendingDecisions: state.pendingDecisions.filter((d) => d.id !== decisionId),
      }));
      if (alwaysAllowInProject) {
        void get().refreshApprovalRules();
      }
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  setSessionPermissionMode: async (sessionId, mode) => {
    try {
      const updated = await bridge().call<SessionDto>('sessions.setPermissionMode', {
        sessionId,
        mode,
      });
      set((state) => ({
        sessions: state.sessions.map((s) => (s.id === updated.id ? updated : s)),
        errorBanner: null,
      }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  setSessionTaskMode: async (sessionId, mode) => {
    try {
      const updated = await bridge().call<SessionDto>('sessions.setTaskMode', { sessionId, mode });
      set((state) => ({
        sessions: state.sessions.map((session) => session.id === updated.id ? updated : session),
        errorBanner: null,
      }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  refreshApprovalRules: async () => {
    try {
      const approvalRules = await bridge().call<ApprovalRuleDto[]>('approvals.rules.list');
      set({ approvalRules });
    } catch {
      // ignore if unavailable
    }
  },

  deleteApprovalRule: async (ruleId) => {
    try {
      await bridge().call<boolean>('approvals.rules.delete', { ruleId });
      set((state) => ({
        approvalRules: state.approvalRules.filter((r) => r.id !== ruleId),
      }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  resolveQuestion: async (decisionId, answers) => {
    try {
      await bridge().call('decisions.resolveQuestion', {
        decisionId,
        answers,
        resolvedBy: 'Desktop IDE',
      });
      set((state) => ({
        pendingDecisions: state.pendingDecisions.filter((d) => d.id !== decisionId),
      }));
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  refreshGitStatus: async (cwd) => {
    try {
      const gitStatus = await bridge().call<GitStatusDto>('git.status', { cwd });
      set({ gitStatus });
      const currentDiff = get().openDiff;
      if (currentDiff && !currentDiff.targetRef) {
        void get().openGitDiff(cwd, currentDiff.path, currentDiff.baseRef ?? undefined, undefined, false);
      }
    } catch {
      set({ gitStatus: null });
    }
  },

  openWorkspaceFile: async (cwd, relativePath) => {
    try {
      const file = await bridge().call<FileContentDto>('files.read', { cwd, relativePath });
      set({ openFile: file, activeTab: 'editor', errorBanner: null });
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  saveOpenFile: async (cwd, content) => {
    const file = get().openFile;
    if (!file) return false;
    try {
      await bridge().call('files.write', { cwd, relativePath: file.relativePath, content });
      set({ openFile: { ...file, content }, errorBanner: null });
      void get().refreshGitStatus(cwd);
      return true;
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
      return false;
    }
  },

  closeOpenFile: () => {
    set((state) => ({
      openFile: null,
      activeTab: state.activeTab === 'editor' ? 'chat' : state.activeTab,
    }));
  },

  openGitDiff: async (cwd, relativePath, baseRef, targetRef, switchTab = true) => {
    try {
      const diff = await bridge().call<GitFileDiffDto>('git.diff', {
        cwd,
        relativePath,
        baseRef,
        targetRef,
      });
      set((state) => ({
        openDiff: diff,
        activeTab: switchTab ? 'diff' : state.activeTab,
        errorBanner: null,
      }));
    } catch (err) {
      if (switchTab) {
        set({ errorBanner: err instanceof Error ? err.message : String(err) });
      }
    }
  },

  closeOpenDiff: () => {
    set((state) => ({
      openDiff: null,
      activeTab: state.activeTab === 'diff' ? 'chat' : state.activeTab,
    }));
  },

  addReviewComment: (chip) => {
    set((state) => ({
      reviewComments: [
        ...state.reviewComments,
        { ...chip, id: `${Date.now()}-${Math.random().toString(36).slice(2, 7)}` },
      ],
    }));
  },

  removeReviewComment: (id) => {
    set((state) => ({
      reviewComments: state.reviewComments.filter((c) => c.id !== id),
    }));
  },

  clearReviewComments: () => set({ reviewComments: [] }),

  toggleAwayMode: async (enabled) => {
    try {
      const awayMode = await bridge().call<AwayModeStateDto>('away.set', { enabled });
      set({ awayMode, errorBanner: null });
      if (!enabled && awayMode.queuedSummaryCount > 0) {
        const summary = await bridge().call<AwaySummaryDto>('away.summary', { clear: true });
        set({
          awaySummary: summary.items.length > 0 ? summary : null,
          awayMode: { ...awayMode, queuedSummaryCount: 0 },
        });
      }
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  loadAwaySummary: async (clear = false) => {
    try {
      const summary = await bridge().call<AwaySummaryDto>('away.summary', { clear });
      set({ awaySummary: summary.items.length > 0 ? summary : null });
    } catch (err) {
      set({ errorBanner: err instanceof Error ? err.message : String(err) });
    }
  },

  dismissAwaySummary: () => set({ awaySummary: null }),

  loadSessionUsage: async (sessionId) => {
    if (get().activeSessionId !== sessionId) return;
    const request = ++sessionUsageRequest;
    try {
      const usage = await bridge().call<SessionUsageDto | null>('usage.session', { sessionId });
      if (request === sessionUsageRequest && get().activeSessionId === sessionId) {
        set({ sessionUsage: usage });
      }
    } catch {
      // Session usage strip is best-effort; do not interrupt the chat with a banner.
    }
  },

  loadWorkspaceUsage: async (workspaceId, days = 14) => {
    const request = ++workspaceUsageRequest;
    set({ usageLoading: true, usageError: null });
    try {
      const usage = await bridge().call<WorkspaceUsageDto | null>('usage.workspace', { workspaceId, days });
      if (request === workspaceUsageRequest) {
        set({ workspaceUsage: usage, usageLoading: false, usageError: null });
      }
    } catch (err) {
      if (request === workspaceUsageRequest) {
        set({ usageLoading: false, usageError: err instanceof Error ? err.message : String(err) });
      }
    }
  },

  setUsageWorkspaceId: (workspaceId) => set({ usageWorkspaceId: workspaceId }),

  handleRuntimeEvent: (ev) => {
    const pushActivity = (entry: ActivityEntry) => {
      set((state) => ({
        activities: [...state.activities.slice(-199), entry],
      }));
    };

    switch (ev.type) {
      case 'session_updated':
        set((state) => {
          const exists = state.sessions.some((s) => s.id === ev.session.id);
          return {
            sessions: exists
              ? state.sessions.map((s) => (s.id === ev.session.id ? ev.session : s))
              : [ev.session, ...state.sessions],
          };
        });
        break;

      case 'turn_queue_updated':
        set((state) => ({
          queuedTurnsBySession: {
            ...state.queuedTurnsBySession,
            [ev.sessionId]: ev.queue,
          },
        }));
        break;

      case 'away_mode_changed':
        set((state) => ({
          awayMode: {
            ...state.awayMode,
            enabled: ev.enabled,
            enabledAt: ev.enabledAt ?? null,
          },
        }));
        break;

      case 'git_status_changed': {
        const activeSession = get().sessions.find((s) => s.id === get().activeSessionId);
        if (
          activeSession &&
          activeSession.cwd.replace(/\\+$/, '').toLowerCase() ===
            ev.cwd.replace(/\\+$/, '').toLowerCase()
        ) {
          set({ gitStatus: ev.status });
          const currentDiff = get().openDiff;
          if (currentDiff && !currentDiff.targetRef) {
            void get().openGitDiff(
              activeSession.cwd,
              currentDiff.path,
              currentDiff.baseRef ?? undefined,
              undefined,
              false,
            );
          }
        }
        break;
      }

      case 'turn_started':
        pendingStreamingTextByTurn.delete(ev.turnId);
        {
          const timer = streamingTextFlushTimers.get(ev.turnId);
          if (timer) clearTimeout(timer);
          streamingTextFlushTimers.delete(ev.turnId);
        }
        set((state) => {
          const existing = state.turnsBySession[ev.sessionId] ?? [];
          if (existing.some((t) => t.id === ev.turnId)) return state;
          const newTurn: TurnDto = {
            id: ev.turnId,
            sessionId: ev.sessionId,
            prompt: ev.prompt,
            status: 'Running',
            assistantText: '',
            startedAt: ev.timestamp,
          };
          const nextLiveUsage = { ...state.liveUsageByTurn };
          delete nextLiveUsage[ev.turnId];
          return {
            turnsBySession: {
              ...state.turnsBySession,
              [ev.sessionId]: [...existing, newTurn],
            },
            liveUsageByTurn: nextLiveUsage,
          };
        });
        break;

      case 'text_delta':
        if (ev.delta.length === 0) break;
        pendingStreamingTextByTurn.set(
          ev.turnId,
          (pendingStreamingTextByTurn.get(ev.turnId) ?? '') + ev.delta,
        );
        if (!streamingTextFlushTimers.has(ev.turnId)) {
          streamingTextFlushTimers.set(
            ev.turnId,
            setTimeout(() => flushStreamingText(ev.turnId), STREAMING_TEXT_FLUSH_INTERVAL_MS),
          );
        }
        break;

      case 'turn_usage':
        set((state) => ({
          liveUsageByTurn: {
            ...state.liveUsageByTurn,
            [ev.turnId]: ev.usage,
          },
        }));
        break;

      case 'tool_started': {
        const activityId = `${ev.turnId}:${ev.toolId}`;
        set((state) => {
          const entry: ActivityEntry = {
            id: activityId,
            sessionId: ev.sessionId,
            turnId: ev.turnId,
            text: ev.summary,
            status: 'running',
            timestamp: ev.timestamp,
          };
          const idx = state.activities.findIndex((a) => a.id === activityId);
          if (idx >= 0) {
            const next = [...state.activities];
            next[idx] = entry;
            return { activities: next };
          }
          return { activities: [...state.activities.slice(-199), entry] };
        });
        break;
      }

      case 'tool_completed': {
        const activityId = `${ev.turnId}:${ev.toolId}`;
        set((state) => {
          const entry: ActivityEntry = {
            id: activityId,
            sessionId: ev.sessionId,
            turnId: ev.turnId,
            text: ev.outputTail ? `${ev.summary} ${ev.outputTail}` : ev.summary,
            status: ev.isError ? 'error' : 'done',
            timestamp: ev.timestamp,
          };
          const idx = state.activities.findIndex((a) => a.id === activityId);
          if (idx >= 0) {
            const next = [...state.activities];
            next[idx] = entry;
            return { activities: next };
          }
          return { activities: [...state.activities.slice(-199), entry] };
        });
        break;
      }

      case 'file_changed': {
        pushActivity({
          id: `${ev.turnId}:file:${ev.timestamp}`,
          sessionId: ev.sessionId,
          turnId: ev.turnId,
          text: `Modified ${ev.paths.join(', ')}`,
          status: 'info',
          timestamp: ev.timestamp,
        });
        const activeSession = get().sessions.find((s) => s.id === get().activeSessionId);
        if (activeSession && activeSession.id === ev.sessionId) {
          void get().refreshGitStatus(activeSession.cwd);
        }
        break;
      }

      case 'activity_note':
        pushActivity({
          id: `${ev.turnId}:note:${ev.timestamp}`,
          sessionId: ev.sessionId,
          turnId: ev.turnId,
          text: ev.message,
          status: 'info',
          timestamp: ev.timestamp,
        });
        break;

      case 'approval_requested':
        set((state) => ({
          pendingDecisions: state.pendingDecisions.some((d) => d.id === ev.decision.id)
            ? state.pendingDecisions
            : [...state.pendingDecisions, ev.decision],
        }));
        break;

      case 'approval_resolved':
        set((state) => ({
          pendingDecisions: state.pendingDecisions.filter((d) => d.id !== ev.decisionId),
        }));
        pushActivity({
          id: `approval:${ev.decisionId}`,
          sessionId: ev.sessionId,
          text: ev.statusText,
          status: ev.decision === 'Allow' ? 'done' : 'error',
          timestamp: ev.timestamp,
        });
        break;

      case 'question_asked':
        set((state) => ({
          pendingDecisions: state.pendingDecisions.some((d) => d.id === ev.decision.id)
            ? state.pendingDecisions
            : [...state.pendingDecisions, { ...ev.decision, questions: ev.questions }],
        }));
        break;

      case 'question_resolved':
        set((state) => ({
          pendingDecisions: state.pendingDecisions.filter((d) => d.id !== ev.decisionId),
        }));
        break;

      case 'turn_completed':
      case 'turn_failed': {
        flushStreamingText(ev.turnId);
        const sessionId = ev.sessionId;
        const finalText = ev.type === 'turn_completed' ? ev.finalText : undefined;
        const errorText = ev.type === 'turn_failed' ? ev.reason : undefined;
        const turnStatus =
          ev.type === 'turn_completed'
            ? 'Completed'
            : ev.interrupted
              ? 'Interrupted'
              : 'Failed';

        set((state) => {
          const streamed = state.streamingTextByTurn[ev.turnId] ?? '';
          const nextStreaming = { ...state.streamingTextByTurn };
          delete nextStreaming[ev.turnId];
          const nextLiveUsage = { ...state.liveUsageByTurn };
          delete nextLiveUsage[ev.turnId];

          const existing = state.turnsBySession[sessionId] ?? [];
          const updatedTurns = existing.map((t) =>
            t.id === ev.turnId
              ? {
                  ...t,
                  status: turnStatus as TurnDto['status'],
                  assistantText: finalText ?? (streamed || t.assistantText),
                  error: errorText ?? t.error,
                  completedAt: ev.timestamp,
                  usage: ev.usage ?? t.usage,
                }
              : t,
          );
          return {
            turnsBySession: { ...state.turnsBySession, [sessionId]: updatedTurns },
            streamingTextByTurn: nextStreaming,
            liveUsageByTurn: nextLiveUsage,
          };
        });

        void get().loadSessionUsage(sessionId);
        const { activeSessionId, activeTab, sessions, usageWorkspaceId, workspaces } = get();
        const finishedSession = sessions.find((s) => s.id === sessionId);
        if (activeTab === 'usage' && finishedSession) {
          const viewedWorkspaceId =
            workspaces.find((w) => w.id === usageWorkspaceId)?.id ??
            sessions.find((s) => s.id === activeSessionId)?.workspaceId ??
            workspaces[0]?.id;
          if (viewedWorkspaceId === finishedSession.workspaceId) {
            void get().loadWorkspaceUsage(viewedWorkspaceId);
          }
        }
        if (finishedSession) {
          void get().refreshGitStatus(finishedSession.cwd);
        }
        break;
      }
    }
  },
}));
