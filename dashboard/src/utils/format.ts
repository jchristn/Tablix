export function formatElapsed(totalMs: number) {
  if (!Number.isFinite(totalMs) || totalMs <= 0) return '0 ms';
  if (totalMs < 1000) return `${Math.round(totalMs)} ms`;
  return `${(totalMs / 1000).toFixed(2)} s`;
}
