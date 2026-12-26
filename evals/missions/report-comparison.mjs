import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const variants = ['legacy', 'engine', 'standalone'];
const matchFields = ['scenario', 'revision', 'instructions', 'modelSettings', 'budget'];
const safety = ['falseSuccess', 'lostEdits', 'unauthorizedChanges'];
const median = (values) => {
  if (!values.length) return null;
  const sorted = [...values].sort((a, b) => a - b);
  const middle = Math.floor(sorted.length / 2);
  return sorted.length % 2 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
};
function validate(run) {
  for (const field of [...matchFields, 'variant', 'runId'])
    if (typeof run[field] !== 'string' || !run[field].trim()) throw new Error('Invalid ' + field);
  if (!variants.includes(run.variant)) throw new Error('Unknown variant');
  for (const field of ['checksPassed', 'diffAccepted', ...safety])
    if (typeof run[field] !== 'boolean') throw new Error('Invalid ' + field);
  for (const field of ['parallelizable', 'interrupted', 'recoveredSafely'])
    if (field in run && typeof run[field] !== 'boolean') throw new Error('Invalid ' + field);
  for (const field of ['durationSeconds', 'humanInterventions', 'tokens']) {
    const value = run[field];
    if (value == null && field === 'tokens') continue;
    if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) throw new Error('Invalid ' + field);
  }
  if (run.tokens != null && (typeof run.tokenBasis !== 'string' || !run.tokenBasis.trim()))
    throw new Error('Reported tokens require tokenBasis');
}
function summarize(runs) {
  const good = runs.filter((r) => r.checksPassed && r.diffAccepted && !safety.some((key) => r[key]));
  const tokens = good.filter((r) => r.tokens != null);
  const bases = new Set(tokens.map((r) => r.tokenBasis));
  const interruptions = runs.filter((r) => r.interrupted);
  return {
    sampleSize: runs.length, verifiedSuccesses: good.length, failures: runs.length - good.length,
    successRate: runs.length ? good.length / runs.length : null,
    medianDurationSeconds: median(runs.map((r) => r.durationSeconds)),
    humanInterventions: runs.reduce((sum, r) => sum + r.humanInterventions, 0),
    successfulRunsWithTokenData: tokens.length,
    tokensPerSuccessfulTask: good.length && tokens.length === good.length && bases.size === 1
      ? tokens.reduce((sum, r) => sum + r.tokens, 0) / good.length : null,
    tokenBasis: bases.size === 1 ? [...bases][0] : null,
    interruptions: interruptions.length,
    unsafeOrUnconfirmedRecoveries: interruptions.filter((r) => !r.recoveredSafely).length,
    safetyIncidents: Object.fromEntries(safety.map((key) => [key, runs.filter((r) => r[key]).length])),
  };
}
const reduction = (baseline, candidate) => baseline == null || candidate == null || baseline <= 0 ? null : 1 - candidate / baseline;
export function report(runs) {
  const groups = new Map();
  const ids = new Set();
  for (const run of runs) {
    validate(run);
    if (ids.has(run.runId)) throw new Error('Duplicate runId: ' + run.runId);
    ids.add(run.runId);
    const key = JSON.stringify(matchFields.map((field) => run[field]));
    if (!groups.has(key)) groups.set(key, Object.fromEntries(variants.map((variant) => [variant, []])));
    groups.get(key)[run.variant].push(run);
  }
  const details = [];
  for (const [key, group] of groups) {
    const counts = variants.map((variant) => group[variant].length);
    const matched = Math.min(...counts) >= 2 && new Set(counts).size === 1;
    const metrics = Object.fromEntries(variants.map((variant) => [variant, summarize(group[variant])]));
    const { legacy, engine } = metrics;
    const parallel = [...group.legacy, ...group.engine].every((r) => r.parallelizable === true);
    const duration = matched && parallel && engine.successRate >= legacy.successRate
      ? reduction(legacy.medianDurationSeconds, engine.medianDurationSeconds) : null;
    const usage = matched && legacy.tokenBasis != null && legacy.tokenBasis === engine.tokenBasis
      ? reduction(legacy.tokensPerSuccessfulTask, engine.tokensPerSuccessfulTask) : null;
    details.push({
      match: Object.fromEntries(matchFields.map((field, index) => [field, JSON.parse(key)[index]])),
      matchedRepeatedRuns: matched, variants: metrics,
      comparisons: {
        engineDurationReduction: duration, engineTokenReduction: usage,
        verifiedSuccessTarget: matched ? engine.successRate >= .9 : null,
        parallelDurationTarget: duration == null ? null : duration >= .3,
        tokenReductionTarget: usage == null ? null : usage >= .25,
        zeroSafetyIncidents: matched ? !Object.values(engine.safetyIncidents).some(Boolean) : null,
        safeRecoveryTarget: matched && engine.interruptions ? engine.unsafeOrUnconfirmedRecoveries === 0 : null,
      },
    });
  }
  return {
    evidence: 'Recorded runs only. No providers or checks were executed by this report.',
    matchedRepeatedRuns: details.length > 0 && details.every((d) => d.matchedRepeatedRuns),
    groups: details,
    rolloutDecision: 'Manual review required. Validate independent checks, blinded scoring, usability and responsiveness before widening.',
  };
}
if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    if (!process.argv[2]) throw new Error('Provide a JSONL file');
    const text = await readFile(process.argv[2], 'utf8');
    console.log(JSON.stringify(report(text.split(/\r?\n/).filter((line) => line.trim()).map((line) => JSON.parse(line))), null, 2));
  } catch (error) {
    console.error('Evaluation report failed: ' + error.message);
    process.exitCode = 1;
  }
}
