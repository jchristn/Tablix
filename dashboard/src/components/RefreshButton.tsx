import Icon from './Icon';

interface RefreshButtonProps {
  OnRefresh: () => void;
  Busy?: boolean;
  Disabled?: boolean;
  TooltipKey?: string;
}

export default function RefreshButton({ OnRefresh, Busy = false, Disabled = false, TooltipKey = 'common.refresh' }: RefreshButtonProps) {
  return (
    <button
      type="button"
      className={`icon-action refresh-button${Busy ? ' busy' : ''}`}
      data-tooltip-key={TooltipKey}
      aria-label="Refresh"
      aria-busy={Busy}
      disabled={Busy || Disabled}
      onClick={OnRefresh}
    >
      <Icon Name="refresh" Size={16} />
    </button>
  );
}
