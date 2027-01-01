import { useState } from 'react';
import { iconOf, sizeOf, viewOf } from './files';
import { Icon } from './Icon';
import { useShare } from './share';
import { Viewer } from './Viewer';

/** A file that can be opened here if the app can show it, saved, or handed to another app. */
export function FileCard({ url, name, size, note, caption }: { url: string; name: string; size: number; note?: string; caption?: string }) {
  const [open, setOpen] = useState(false);
  const { shares, share, problem } = useShare(url, name);
  const view = viewOf(name);
  const about = (
    <>
      <Icon name={iconOf(name)} />
      <span>
        <span className="t">{name}</span>
        <span className="small">{note ? `${sizeOf(size)} · ${note}` : sizeOf(size)}</span>
      </span>
    </>
  );

  return (
    <figure className="file">
      {view === 'picture' && <img src={url} alt={name} onClick={() => setOpen(true)} />}
      <figcaption>
        {view ? (
          <button type="button" className="open" aria-label={`Open ${name}`} onClick={() => setOpen(true)}>
            {about}
          </button>
        ) : (
          <span className="open">{about}</span>
        )}
        {shares && (
          <button type="button" className="icon" aria-label="Share" onClick={() => void share()}>
            <Icon name="share" />
          </button>
        )}
        <a className="icon" aria-label="Save" href={url} download={name}>
          <Icon name="save" />
        </a>
      </figcaption>
      {caption && <p>{caption}</p>}
      {problem && <p className="problem">{problem}</p>}
      {open && <Viewer url={url} name={name} size={size} onClose={() => setOpen(false)} />}
    </figure>
  );
}
