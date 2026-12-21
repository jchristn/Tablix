import Icon from './Icon';

/** Says that a build replaces saved context. Shown only when there is context to lose. */
export default function OverwriteWarning() {
  return (
    <p className="context-build-note warning" role="note">
      <Icon Name="alert" />
      <span>Existing context, including anything you wrote, will be overwritten.</span>
    </p>
  );
}
