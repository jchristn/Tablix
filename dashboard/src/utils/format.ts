export function formatElapsed(totalMs: number) {
  if (!Number.isFinite(totalMs) || totalMs <= 0) return '0 ms';
  if (totalMs < 1000) return `${Math.round(totalMs)} ms`;
  return `${(totalMs / 1000).toFixed(2)} s`;
}

/** Minutes and seconds, such as 1:05. */
export function formatClock(totalMs: number) {
  const seconds = Math.max(0, Math.floor(totalMs / 1000));
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}
