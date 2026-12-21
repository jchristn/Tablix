import { useEffect, useState } from 'react';

/** Time since a start, updated every second. */
export default function ElapsedTime({ StartedAt }: { StartedAt: number }) {
  const [now, setNow] = useState(() => Date.now());

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);

  const seconds = Math.max(0, Math.floor((now - StartedAt) / 1000));
  return <span className="elapsed-time">{Math.floor(seconds / 60)}:{String(seconds % 60).padStart(2, '0')}</span>;
}
