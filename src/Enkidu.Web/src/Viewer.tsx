import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { rowsOf } from './csv';
import { sizeOf, viewOf } from './files';
import { Icon } from './Icon';
import { Markdown } from './Markdown';
import { PdfPages } from './PdfPages';
import { useShare } from './share';
import { useZoom } from './zoom';

// More than this would make the screen slow to draw, so the rest is left to the saved file.
const longest = 1024 * 1024;
const mostRows = 1000;

/** A file shown over the screen, with Save and Share. Shut as a sheet is, by the phone's back gesture too. */
export function Viewer({ url, name, size, onClose }: { url: string; name: string; size?: number; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const stage = useRef<HTMLDivElement>(null);
  const [failed, setFailed] = useState(false);
  const { shares, share, problem } = useShare(url, name);
  const kind = viewOf(name)!;
  const zooms = kind === 'picture' || kind === 'pdf';
  useLayoutEffect(() => dialog.current!.showModal(), []);
  const zoom = useZoom(stage, zooms);

  return createPortal(
    <dialog ref={dialog} className={zooms ? 'viewer dark' : 'viewer'} aria-label={name} onClose={onClose}>
      <header className="bar">
        <button type="button" className="icon" aria-label="Back" onClick={() => dialog.current!.close()}>
          <Icon name="back" />
        </button>
        <h1>
          <span className="title">{name}</span>
          {size !== undefined && <span className="sub">{sizeOf(size)}</span>}
        </h1>
        {shares && (
          <button type="button" className="icon" aria-label="Share" onClick={() => void share()}>
            <Icon name="share" />
          </button>
        )}
        <a className="icon" aria-label="Save" href={url} download={name}>
          <Icon name="save" />
        </a>
      </header>
      <p className="problem" role="alert">
        {failed ? 'It could not be opened. Save it instead.' : problem}
      </p>
      <div className={zooms ? 'stage zooms' : 'stage'} ref={stage}>
        {kind === 'picture' ? (
          <div className="picture">
            <img src={url} alt={name} onError={() => setFailed(true)} />
          </div>
        ) : kind === 'pdf' ? (
          <PdfPages url={url} zoom={zoom} onFail={() => setFailed(true)} />
        ) : (
          <Written url={url} kind={kind} onFail={() => setFailed(true)} />
        )}
      </div>
    </dialog>,
    document.body,
  );
}

function Written({ url, kind, onFail }: { url: string; kind: string; onFail: () => void }) {
  const [text, setText] = useState<{ all: string; cut: boolean }>();
  useEffect(() => {
    const read = async () => {
      const response = await fetch(url);
      if (!response.ok) {
        throw new Error();
      }

      const file = await response.blob();
      setText({ all: await file.slice(0, longest).text(), cut: file.size > longest });
    };
    void read().catch(onFail);
  }, [url]);

  if (!text) {
    return null;
  }

  const rows = kind === 'csv' ? rowsOf(text.all) : [];
  return (
    <div className="read">
      {kind === 'csv' ? (
        <div className="wide">
          <table>
            <tbody>
              {rows.slice(0, mostRows).map((row, index) => (
                <tr key={index}>
                  {row.map((value, column) => (
                    <td key={column}>{value}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : kind === 'markdown' ? (
        <div className="prose">
          <Markdown text={text.all} />
        </div>
      ) : (
        <pre>{text.all}</pre>
      )}
      {(text.cut || rows.length > mostRows) && <p className="small">The rest is in the saved file.</p>}
    </div>
  );
}
