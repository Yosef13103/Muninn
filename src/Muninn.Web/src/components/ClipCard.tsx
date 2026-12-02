import { useState } from 'react';
import type { Clip } from '../bridge/types';
import {toErrorInfo} from '../bridge/errors';
import { formatDuration, formatSize, formatTime, initial, swatch } from '../lib/format';
import { UNAVAILABLE } from '../lib/unavailable';
import { Icon, Thumbnail, UnavailableButton } from './common';

interface ClipCardProps {
  clip: Clip;
  onOpen: (clip: Clip) => void;
  onEdit: (clip: Clip) => void; onFavorite?: (clip:Clip)=>Promise<void>;
}

export function ClipCard({ clip, onOpen, onEdit, onFavorite }: ClipCardProps) {
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState<string|null>(null);
  const aria = [
    clip.title,
    clip.game,
    clip.durationSeconds === null ? 'duration unknown' : formatDuration(clip.durationSeconds),
    clip.combined ? 'combined' : '',
    clip.favorite ? 'favorite' : '',
  ]
    .filter(Boolean)
    .join(', ');
  return (
    <div className="card">
      <button
        type="button"
        className="thumb"
        style={{ background: 'var(--raised)' }}
        onClick={() => onOpen(clip)}
        aria-label={aria}
        data-cid={clip.id}
      >
        <Thumbnail url={clip.thumbnailUrl} />
        <span className="badges">
          {clip.combined ? (
            <span className="badge b-dark">
              <Icon name="layers" className="ic-12" />
              Combined
            </span>
          ) : null}
        </span>
        <span className="dur">{formatDuration(clip.durationSeconds)}</span>
      </button>
      <UnavailableButton className="chk" label={`Select ${clip.title}`} reason={UNAVAILABLE.select}>
        <Icon name="check" className="ic-12" />
      </UnavailableButton>
      <div className={clip.favorite ? 'tact keep' : 'tact'}>
        {onFavorite?<button type="button" className={clip.favorite?'tbtn on':'tbtn'} aria-label={`Favorite ${clip.title}`} aria-pressed={clip.favorite} disabled={busy} onClick={()=>{
          setBusy(true);setError(null);void onFavorite(clip).catch(e=>setError(toErrorInfo(e).message)).finally(()=>setBusy(false));
        }}><Icon name={clip.favorite?'starf':'star'}/></button>:<UnavailableButton
          className={clip.favorite ? 'tbtn on' : 'tbtn'}
          label={`Favorite ${clip.title}`}
          reason={UNAVAILABLE.favorite}
          pressed={clip.favorite}
        ><Icon name={clip.favorite ? 'starf' : 'star'} /></UnavailableButton>}
        <button
          type="button"
          className="tbtn"
          onClick={() => onEdit(clip)}
          aria-label={`Trim ${clip.title}`}
          title="Open quick edit"
        >
          <Icon name="scissors" />
        </button>
        <button type="button" className="tbtn" aria-label={`Open details for ${clip.title}`} onClick={()=>onOpen(clip)}>
          <Icon name="more" />
        </button>
      </div>
      {error && <span role="alert" className="sub">{error}</span>}`n      <div className="cmeta">
        <span className="gsw gico" style={{ background: swatch(clip.game) }}>
          {initial(clip.game)}
        </span>
        <div className="tx">
          <div className="ct" title={clip.title}>
            {clip.title}
          </div>
          <div className="cm">
            {clip.game}
            <span>·</span>
            <span className="tnum">{formatTime(clip.capturedAt)}</span>
            <span>·</span>
            <span className="tnum">{formatSize(clip.sizeBytes)}</span>
          </div>
          <div className="ctags">
            {clip.tags.slice(0, 2).map((tag, index) => (
              <span key={`${index}-${tag}`} className="tagtxt">
                #{tag}
              </span>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}
