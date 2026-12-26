import test from 'node:test';
import assert from 'node:assert/strict';
import { report } from './report-comparison.mjs';

const sample = (variant, i, changes = {}) => ({
  runId: variant + '-' + i, variant, scenario: 'feature', revision: 'abc',
  instructions: 'same', modelSettings: 'same', budget: 'same', checksPassed: true,
  diffAccepted: true, falseSuccess: false, lostEdits: false, unauthorizedChanges: false,
  durationSeconds: variant === 'engine' ? 70 : 100, humanInterventions: 1,
  tokens: variant === 'engine' ? 75 : 100, tokenBasis: 'input+output', parallelizable: true, ...changes,
});
const runs = (changes = {}) => ['legacy', 'engine', 'standalone'].flatMap((v) => [0, 1].map((i) => sample(v, i, changes)));
test('matched repeated runs report targets', () => {
  const result = report(runs());
  assert.equal(result.matchedRepeatedRuns, true);
  const targets = result.groups[0].comparisons;
  assert.ok(Math.abs(targets.engineDurationReduction - .3) < 1e-10);
  assert.equal(targets.tokenReductionTarget, true);
  assert.equal(targets.zeroSafetyIncidents, true);
});
test('missing usage and unmatched runs do not establish targets', () => {
  const result = report(runs({ tokens: null }).slice(0, -1));
  assert.equal(result.matchedRepeatedRuns, false);
  assert.equal(result.groups[0].comparisons.tokenReductionTarget, null);
  assert.equal(result.groups[0].comparisons.verifiedSuccessTarget, null);
});
test('safety and recovery failures are reported', () => {
  const result = report(runs({ interrupted: true, recoveredSafely: false, lostEdits: true }));
  assert.equal(result.groups[0].comparisons.zeroSafetyIncidents, false);
  assert.equal(result.groups[0].comparisons.safeRecoveryTarget, false);
});
test('invalid records and duplicate IDs rejected', () => {
  assert.throws(() => report([sample('engine', 1), sample('engine', 1)]));
  assert.throws(() => report([sample('engine', 1, { tokens: NaN })]));
  assert.throws(() => report([sample('engine', 1, { tokenBasis: null })]));
});
test('incompatible token accounting remains unknown', () => {
  const result = report(runs().map((r) => ({ ...r, tokenBasis: r.variant })));
  assert.equal(result.groups[0].comparisons.engineTokenReduction, null);
});
