import { useState } from 'react';
import { sizeOf, typeOf } from './files';
import { Icon } from './Icon';

/** A file that can be saved, or handed to another app where the browser can do that. */
export function FileCard({ url, name, size, caption }: { url: string; name: string; size: number; caption?: string }) {
  const [problem, setProblem] = useState('');
  const type = typeOf(name);
  const shares = type !== undefined && !!navigator.canShare?.({ files: [new File([], name, { type })] });

  async function share() {
    setProblem('');
    try {
      const response = await fetch(url);
      if (!response.ok) {
        throw new Error();
      }

      await navigator.share({ files: [new File([await response.blob()], name, { type })] });
    } catch (failure) {
      // Closing the phone's list of apps is no failure.
      if ((failure as Error).name !== 'AbortError') {
        setProblem('It could not be shared. Save it instead.');
      }
    }
  }

  return (
    <figure className="file">
      {type?.startsWith('image/') && <img src={url} alt={name} />}
      <figcaption>
        <Icon name="file" />
        <span>
          <span className="t">{name}</span>
          <span className="small">{sizeOf(size)}</span>
        </span>
        <a className="link" href={url} download={name}>
          Save
        </a>
        {shares && (
          <button type="button" className="link" onClick={() => void share()}>
            Share
          </button>
        )}
      </figcaption>
      {caption && <p>{caption}</p>}
      {problem && <p className="problem">{problem}</p>}
    </figure>
  );
}
