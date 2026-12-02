import { useState } from 'react';
import type { CSSProperties, ReactNode } from 'react';
import type { AppStore } from '../state/store';
import type { UiPatch } from '../state/ui';

export type Commands = Pick<
  AppStore,
  'refresh' | 'setQuery' | 'setSort' | 'setFavorite' | 'setLibraryFilter' | 'importClip' | 'setOffset' | 'windowCommand' | 'dismissNotices' | 'updateSetting' | 'readAnnotation' | 'saveAnnotation'
>;
export type UpdateUi = (patch: UiPatch) => void;

export function Icon({ name, className, style }: { name: string; className?: string; style?: CSSProperties }) {
  return <i className={`ic ic-${name}${className ? ` ${className}` : ''}`} style={style} aria-hidden="true" />;
}

interface UnavailableButtonProps {
  reason: string;
  className?: string;
  label?: string;
  role?: string;
  style?: CSSProperties;
  pressed?: boolean;
  children?: ReactNode;
}

/** A visible affordance with no backing service: disabled, and it says why. */
export function UnavailableButton({
  reason,
  className,
  label,
  role,
  style,
  pressed,
  children,
}: UnavailableButtonProps) {
  return (
    <button
      type="button"
      className={className}
      style={style}
      role={role}
      disabled
      title={reason}
      aria-label={label}
      aria-description={reason}
      aria-pressed={pressed}
      data-unavailable="true"
    >
      {children}
    </button>
  );
}

interface EstateProps {
  icon?: string;
  error?: boolean;
  title: string;
  children?: ReactNode;
  actions?: ReactNode;
  role?: 'status' | 'alert';
}

export function Estate({ icon, error, title, children, actions, role }: EstateProps) {
  return (
    <div className="estate" role={role}>
      {icon ? (
        <div className={error ? 'ei err' : 'ei'}>
          <Icon name={icon} className="ic-32" />
        </div>
      ) : null}
      <h3>{title}</h3>
      {children ? <p>{children}</p> : null}
      {actions ? <div className="acts">{actions}</div> : null}
    </div>
  );
}

export function Banner({ icon, warn, children }: { icon: string; warn?: boolean; children: ReactNode }) {
  return (
    <div className="banner" style={{ marginTop: 6 }}>
      <span className={warn ? 'bi warn' : 'bi'}>
        <Icon name={icon} />
      </span>
      {children}
    </div>
  );
}

/** Renders only the host's scoped thumbnail; otherwise a neutral placeholder. */
export function Thumbnail({ url }: { url: string | null }) {
  const [failed, setFailed] = useState<string | null>(null);
  if (url === null || failed === url) {
    return (
      <span
        aria-hidden="true"
        style={{ position: 'absolute', inset: 0, display: 'grid', placeItems: 'center', color: 'var(--fg3)' }}
      >
        <Icon name="film" className="ic-32" />
      </span>
    );
  }
  return (
    <img
      src={url}
      alt=""
      loading="lazy"
      decoding="async"
      draggable={false}
      onError={() => setFailed(url)}
      style={{ position: 'absolute', inset: 0, width: '100%', height: '100%', objectFit: 'cover' }}
    />
  );
}
