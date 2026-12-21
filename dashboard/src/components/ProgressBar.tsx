interface ProgressBarProps {
  Label: string;
  /** Leave out when the remaining work is unknown. */
  Percent?: number;
  Failed?: boolean;
}

export default function ProgressBar({ Label, Percent, Failed = false }: ProgressBarProps) {
  const unknown = Percent == null;
  return (
    <div className={`progress-bar${unknown ? ' indeterminate' : ''}${Failed ? ' failed' : ''}`} role="progressbar" aria-label={Label} aria-valuemin={0} aria-valuemax={100} aria-valuenow={Percent}>
      <div style={unknown ? undefined : { width: `${Percent}%` }} />
    </div>
  );
}
