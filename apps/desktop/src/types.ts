export type SessionStatus = 'Idle' | 'Running';
export type TurnStatus = 'Running' | 'Completed' | 'Failed' | 'Interrupted';
export type DecisionKind = 'Approval' | 'Question';
export type ApprovalDecision = 'Allow' | 'Deny';
export type PermissionMode = 'Supervised' | 'AutoAcceptEdits' | 'Auto' | 'FullAccess';
export type AgentTaskMode = 'Build' | 'Plan';
export type FollowUpMode = 'Queue' | 'Steer';
export type PlanStepStatus = 'Pending' | 'InProgress' | 'Completed';

export interface TurnModelOptionsDto {
  model?: string;
  effort?: string;
}

export interface ProviderModelDto {
  id: string;
  name: string;
  efforts: string[];
  defaultEffort?: string;
}

export interface ProviderLimitWindowDto {
  name: string;
  usedPercent: number;
  resetsAt?: string | null;
  windowDurationMinutes?: number | null;
}

export interface ProviderLimitsDto {
  provider: string;
  windows: ProviderLimitWindowDto[];
  retrievedAt: string;
  status?: string | null;
}

export interface QueuedTurnDto {
  id: string;
  sessionId: string;
  prompt: string;
  queuedAt: string;
  modelOptions?: TurnModelOptionsDto;
}

export interface ApprovalRuleDto {
  id: string;
  workspacePath: string;
  toolName: string;
  pattern?: string | null;
  createdAt: string;
}

export interface WorkspaceDto {
  id: string;
  name: string;
  rootPath: string;
  createdAt: string;
}

export interface SessionDto {
  id: string;
  shortId: string;
  workspaceId: string;
  provider: string;
  cwd: string;
  engineSessionId?: string | null;
  title: string;
  status: SessionStatus;
  createdAt: string;
  updatedAt: string;
  permissionMode?: PermissionMode;
  taskMode?: AgentTaskMode;
  label?: string;
}

export interface TaskPlanItemDto {
  id: string;
  text: string;
  status: PlanStepStatus;
}

export interface TaskPlanDto {
  sessionId: string;
  items: TaskPlanItemDto[];
  updatedAt: string;
}

export interface TurnDto {
  id: string;
  sessionId: string;
  prompt: string;
  status: TurnStatus;
  assistantText?: string | null;
  error?: string | null;
  startedAt: string;
  completedAt?: string | null;
  usage?: TurnUsageDto | null;
}

export interface ModelUsageDto {
  model: string;
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens: number;
  cacheWriteTokens: number;
  costUsd?: number | null;
  contextWindowTokens?: number | null;
}

export interface TurnUsageDto {
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens: number;
  cacheWriteTokens: number;
  costUsd?: number | null;
  model?: string | null;
  contextUsedTokens?: number | null;
  contextWindowTokens?: number | null;
  models?: ModelUsageDto[] | null;
}

export interface UsageTotalsDto {
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens: number;
  cacheWriteTokens: number;
  costUsd?: number | null;
  turnCount: number;
}

export interface SessionUsageDto {
  sessionId: string;
  sessionLabel: string;
  provider: string;
  workspaceId: string;
  totals: UsageTotalsDto;
  contextUsedTokens?: number | null;
  contextWindowTokens?: number | null;
  model?: string | null;
}

export interface ModelUsageTotalsDto {
  model: string;
  provider: string;
  totals: UsageTotalsDto;
}

export interface DailyUsageDto {
  date: string;
  totals: UsageTotalsDto;
}

export interface WorkspaceUsageDto {
  workspaceId: string;
  workspaceName: string;
  days: number;
  totals: UsageTotalsDto;
  sessions: SessionUsageDto[];
  models: ModelUsageTotalsDto[];
  daily: DailyUsageDto[];
}

export interface QuestionOptionDto {
  label: string;
  description: string;
}

export interface QuestionItemDto {
  question: string;
  header: string;
  multiSelect: boolean;
  options: QuestionOptionDto[];
  isSecret?: boolean;
}

export interface QuestionAnswerDto {
  question: string;
  answer: string;
}

export interface PendingDecisionDto {
  id: string;
  sessionId?: string | null;
  turnId?: string | null;
  kind: DecisionKind;
  source: string;
  cwd: string;
  toolName: string;
  payload: Record<string, unknown>;
  sessionLabel?: string | null;
  hasSecretFields: boolean;
  createdAt: string;
  questions?: QuestionItemDto[];
}

export interface RuntimeStatusDto {
  version: string;
  processId: number;
  startedAt: string;
  workspaceCount: number;
  sessionCount: number;
  activeTurnCount: number;
  pendingDecisionCount: number;
  providers: string[];
  channels: string[];
  awayModeEnabled?: boolean;
  missionPlannerEnabled?: boolean;
}

export interface AwayModeStateDto {
  enabled: boolean;
  enabledAt?: string | null;
  queuedSummaryCount: number;
}

export interface AwaySummaryItemDto {
  id: string;
  kind: string;
  sessionId?: string | null;
  sessionLabel?: string | null;
  summary: string;
  timestamp: string;
}

export interface AwaySummaryDto {
  awayModeEnabled: boolean;
  since?: string | null;
  items: AwaySummaryItemDto[];
}

export interface CredentialStoreStatusDto {
  backend: string;
  configuredKeys: string[];
}

export interface FileEntryDto {
  name: string;
  relativePath: string;
  isDirectory: boolean;
  size?: number | null;
}

export interface FileContentDto {
  relativePath: string;
  content: string;
}

export interface AgentPluginManifestDto {
  manifestVersion: number; id: string; name: string; version: string; description: string;
  source: string; providers: string[]; skills: string[]; capabilities: string[];
  enabled: boolean; installedAt: string;
}
export interface AgentPluginCatalogEntryDto { id: string; name: string; version: string; description: string; source: string; providers: string[] }
export interface AgentSkillDto { name: string; description: string; content: string; path: string; scope: string; providers: string[]; pluginId?: string | null }
export interface WorkflowStepDto { id: string; kind: string; name: string; prompt?: string | null; provider?: string | null; requiresApproval: boolean }
export interface WorkflowDefinitionDto {
  id: string; name: string; description: string; version: number; workspacePath?: string | null;
  steps: WorkflowStepDto[]; enabled: boolean; updatedAt: string;
}
export interface WorkflowRunDto {
  id: string; workflowId: string; workflowName: string; status: string; currentStep: number;
  stepStatuses: string[]; error?: string | null; startedAt: string; completedAt?: string | null;
  stepResults?: string[] | null;
}

export interface GitFileChangeDto {
  path: string;
  status: string;
  additions: number;
  deletions: number;
  isStaged?: boolean;
}

export interface GitCommitResultDto {
  ok: boolean;
  commitSha?: string | null;
  message: string;
}

export interface GitPushResultDto {
  ok: boolean;
  message: string;
}

export interface PullRequestCheckDto {
  name: string;
  status: string;
  conclusion?: string | null;
  detailsUrl?: string | null;
}

export interface PullRequestInfoDto {
  exists: boolean;
  number?: number | null;
  title?: string | null;
  url?: string | null;
  state?: string | null;
  checks: PullRequestCheckDto[];
  error?: string | null;
}

export interface PullRequestFeedbackItemDto {
  id: string;
  kind: string;
  author: string;
  body: string;
  path?: string | null;
  line?: number | null;
  url?: string | null;
}

export interface PullRequestFeedbackDto {
  exists: boolean;
  number?: number | null;
  url?: string | null;
  items: PullRequestFeedbackItemDto[];
  error?: string | null;
}

export interface VillageDistrictDto {
  id: string;
  slug: string;
  name: string;
  role: string;
  category: string;
  provider: string;
  systemPrompt: string;
  keywords: string[];
  gridX: number;
  gridY: number;
  level: number;
  missionsCompleted: number;
  isTownHall: boolean;
  activeSessionId?: string | null;
  status: string;
}

export interface VillageStateDto {
  workspacePath: string;
  townHallLevel: number;
  totalMissions: number;
  districts: VillageDistrictDto[];
}

export interface VillageRouteResultDto {
  primary: VillageDistrictDto;
  matched: VillageDistrictDto[];
  reason: string;
}

export interface VillageDispatchResultDto {
  district: VillageDistrictDto;
  session: SessionDto;
  turn: TurnDto;
  routingReason: string;
}

export interface GitStatusDto {
  isGitRepo: boolean;
  branch?: string | null;
  totalAdditions: number;
  totalDeletions: number;
  changes: GitFileChangeDto[];
}

export interface GitFileDiffDto {
  path: string;
  originalContent: string;
  modifiedContent: string;
  baseRef?: string | null;
  targetRef?: string | null;
}

export interface GitCommitSummaryDto {
  sha: string;
  shortSha: string;
  subject: string;
  author: string;
  date: string;
}

export interface ReviewCommentChip {
  id: string;
  filePath: string;
  startLine: number;
  endLine: number;
  snippet: string;
  comment: string;
}

export interface GitWorktreeDto {
  path: string;
  branch?: string | null;
  headSha?: string | null;
  isMain: boolean;
}

export interface WorkspaceCheckpointDto {
  id: string;
  repoPath: string;
  label: string;
  branch: string;
  createdAt: string;
  files: string[];
}

export interface CrossAgentReviewResultDto {
  reviewerSession: SessionDto;
  reviewTurn: TurnDto;
  diffSummaryPreview: string;
}

export interface TeamMemberSpecDto {
  role: string;
  provider: string;
  prompt: string;
  useWorktree?: boolean;
  branchName?: string;
}

export interface TeamMemberRunDto {
  role: string;
  provider: string;
  session: SessionDto;
  turn: TurnDto;
  worktreeBranch?: string | null;
}

export interface AgentTeamRunDto {
  id: string;
  teamName: string;
  workspacePath: string;
  members: TeamMemberRunDto[];
  createdAt: string;
}

export interface ActivityEntry {
  id: string;
  sessionId?: string | null;
  turnId?: string | null;
  text: string;
  status: 'running' | 'done' | 'error' | 'info';
  timestamp: string;
}

export type RuntimeEvent =
  | { type: 'turn_started'; sessionId: string; turnId: string; prompt: string; announced: boolean; timestamp: string }
  | { type: 'text_delta'; sessionId: string; turnId: string; delta: string; timestamp: string }
  | { type: 'turn_usage'; sessionId: string; turnId: string; usage: TurnUsageDto; timestamp: string }
  | { type: 'tool_started'; sessionId: string; turnId: string; toolId: string; toolName: string; summary: string; command?: string; timestamp: string }
  | { type: 'tool_output_delta'; sessionId: string; turnId: string; toolId: string; tailOutput: string; timestamp: string }
  | { type: 'tool_completed'; sessionId: string; turnId: string; toolId: string; isError: boolean; summary: string; outputTail?: string; timestamp: string }
  | { type: 'file_changed'; sessionId: string; turnId: string; paths: string[]; status: string; timestamp: string }
  | { type: 'activity_note'; sessionId: string; turnId: string; message: string; timestamp: string }
  | { type: 'approval_requested'; decision: PendingDecisionDto; timestamp: string }
  | { type: 'approval_resolved'; decisionId: string; sessionId?: string; decision: ApprovalDecision; resolvedBy: string; statusText: string; timestamp: string }
  | { type: 'question_asked'; decision: PendingDecisionDto; questions: QuestionItemDto[]; timestamp: string }
  | { type: 'question_resolved'; decisionId: string; sessionId?: string; answers?: QuestionAnswerDto[]; resolvedBy: string; statusText: string; timestamp: string }
  | { type: 'git_status_changed'; cwd: string; status: GitStatusDto; timestamp: string }
  | { type: 'turn_queue_updated'; sessionId: string; queue: QueuedTurnDto[]; timestamp: string }
  | { type: 'turn_completed'; sessionId: string; turnId: string; finalText?: string; timestamp: string; usage?: TurnUsageDto | null }
  | { type: 'turn_failed'; sessionId: string; turnId: string; reason: string; interrupted: boolean; timestamp: string; usage?: TurnUsageDto | null }
  | { type: 'session_updated'; session: SessionDto; timestamp: string }
  | { type: 'away_mode_changed'; enabled: boolean; enabledAt?: string | null; timestamp: string };

export interface PocketPilotBridgeApi {
  call<T = unknown>(method: string, params?: Record<string, unknown>): Promise<T>;
  getConnection(): Promise<{ connected: boolean; endpoint: string }>;
  pickFolder(): Promise<string | null>;
  onRuntimeEvent(cb: (event: RuntimeEvent) => void): () => void;
  onConnectionChanged(cb: (state: { connected: boolean; endpoint: string }) => void): () => void;
  onCloseShortcut?(cb: () => void): () => void;
  terminal: {
    listProfiles(): Promise<Array<{ id: string; label: string; shell: string; kind: string }>>;
    create(
      id: string,
      cwd: string,
      profileId?: string,
    ): Promise<{ id: string; cwd: string; profileId: string; profileLabel: string; scrollback?: string }>;
    write(id: string, data: string): Promise<void>;
    kill(id: string): Promise<void>;
    onData(cb: (payload: { id: string; data: string }) => void): () => void;
    onExit(cb: (payload: { id: string; code: number | null }) => void): () => void;
  };
}

declare global {
  interface Window {
    pocketpilot?: PocketPilotBridgeApi;
  }
}
