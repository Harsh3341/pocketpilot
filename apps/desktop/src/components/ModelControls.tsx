import { useEffect, useState } from 'react';
import { useRuntimeStore } from '../store/useRuntimeStore';
import type { ProviderModelDto, SessionDto } from '../types';

const selectClass = 'max-w-56 rounded-md border border-zinc-700 bg-zinc-900 px-2 py-1 text-zinc-200 focus-visible:outline focus-visible:outline-indigo-500 disabled:opacity-50';

function effortLabel(effort: string): string {
  return effort === 'xhigh' ? 'Extra high' : effort.charAt(0).toUpperCase() + effort.slice(1);
}

export function ModelControls({ session }: { session: SessionDto }) {
  const options = useRuntimeStore((state) => state.modelOptionsBySession[session.id]);
  const setModelOptions = useRuntimeStore((state) => state.setModelOptions);
  const connected = useRuntimeStore((state) => state.connected);
  const [catalog, setCatalog] = useState<ProviderModelDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const provider = session.provider;
  const supported = provider === 'codex' || provider === 'claude';

  useEffect(() => {
    if (!supported || !connected) return;
    let canceled = false;
    void window.pocketpilot?.call<ProviderModelDto[]>('providers.models', { provider }).then((data) => {
      if (!canceled) {
        setCatalog(data);
        setError(null);
      }
    }).catch((err: unknown) => {
      if (!canceled) setError(err instanceof Error ? err.message : String(err));
    });
    return () => { canceled = true; };
  }, [provider, supported, connected, attempt]);

  if (!supported) return null;

  const models = catalog ?? [];
  const selectedModel = models.find((model) => model.id === options?.model);
  const efforts = selectedModel?.efforts ?? (provider === 'claude' ? models[0]?.efforts : undefined) ?? [];
  const defaultEffort = selectedModel?.defaultEffort;
  const effort = options?.effort ?? defaultEffort ?? '';

  return (
    <div className="mb-2 flex flex-wrap items-center gap-x-3 gap-y-1.5 text-xs text-zinc-400">
      <label className="flex items-center gap-1.5">
        Model
        <select
          className={selectClass}
          value={options?.model ?? ''}
          disabled={!connected || models.length === 0}
          onChange={(event) => {
            const model = models.find((entry) => entry.id === event.target.value);
            setModelOptions(session.id, { model: model?.id, effort: model?.defaultEffort });
          }}
        >
          <option value="">{provider === 'codex' ? 'Thread setting' : 'Provider default'}</option>
          {options?.model && !selectedModel && <option value={options.model}>{options.model}</option>}
          {models.map((model) => <option key={model.id} value={model.id}>{model.name}</option>)}
        </select>
      </label>
      <label className="flex items-center gap-1.5">
        Effort
        <select
          className={selectClass}
          value={effort}
          disabled={!connected || efforts.length === 0}
          onChange={(event) => setModelOptions(session.id, { model: options?.model, effort: event.target.value || undefined })}
        >
          {!defaultEffort && (
            <option value="">{provider === 'codex' && !options?.model ? 'Select a model' : 'Default'}</option>
          )}
          {efforts.map((level) => (
            <option key={level} value={level}>
              {effortLabel(level)}{level === defaultEffort ? ' (default)' : ''}
            </option>
          ))}
        </select>
      </label>
      {error ? (
        <button
          type="button"
          className="text-amber-300 underline"
          title={error}
          onClick={() => {
            setError(null);
            setAttempt(attempt + 1);
          }}
        >
          Retry loading models
        </button>
      ) : connected && models.length === 0 && (
        <span aria-live="polite">{catalog ? 'No models available' : 'Loading models…'}</span>
      )}
    </div>
  );
}
