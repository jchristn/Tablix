import { formatClock } from '../utils/format';
import { useNow } from '../utils/useNow';

/** Time since a start, updated every second. */
export default function ElapsedTime({ StartedAt }: { StartedAt: number }) {
  return <span className="elapsed-time">{formatClock(useNow() - StartedAt)}</span>;
}
