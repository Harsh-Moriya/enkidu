import { useEffect, useState } from 'react';
import { filesOfChat, said, type AgentFile } from './api';
import { iconOf, sizeOf } from './files';
import { Icon, Lead } from './Icon';
import { when } from './names';
import { PageBar } from './PageBar';

const kinds = ['All', 'Made here', 'Sent by you'] as const;

/** The files that belong to a chat: what was made in it, and what the user sent to it. */
export function ChatFiles({ id, title }: { id: string; title: string | null }) {
  const [files, setFiles] = useState<{ made: AgentFile[]; sent: AgentFile[] } | null>(null);
  const [kind, setKind] = useState<(typeof kinds)[number]>('All');
  const [problem, setProblem] = useState('');
  useEffect(() => void filesOfChat(id).then(setFiles, failure => setProblem(said(failure))), [id]);

  const group = (label: (typeof kinds)[number], items: AgentFile[]) =>
    (kind === 'All' || kind === label) &&
    items.length > 0 && (
      <section className="col" aria-label={label}>
        <h2 className="group">{label}</h2>
        <div className="list">
          {items.map(file => (
            <a key={file.id} className="row" href={`#/file/${file.id}`}>
              <Lead icon={iconOf(file.name)} />
              <span>
                <span className="t">{file.name}</span>
                <span className="small">{`${sizeOf(file.sizeBytes)} · ${when(file.updatedAt)}`}</span>
              </span>
              <Icon name="next" />
            </a>
          ))}
        </div>
      </section>
    );
  const shown = files && (kind === 'Made here' ? files.made : kind === 'Sent by you' ? files.sent : [...files.made, ...files.sent]);

  return (
    <>
      <PageBar title="Files" sub={title ?? 'of this chat'} backTo={`/chat/${id}`} />
      <div className="scroll">
        <div className="narrow">
          <div className="chips" role="group" aria-label="From">
            {kinds.map(one => (
              <button key={one} type="button" aria-pressed={one === kind} onClick={() => setKind(one)}>
                {one}
              </button>
            ))}
          </div>
          {files && group('Made here', files.made)}
          {files && group('Sent by you', files.sent)}
          {shown?.length === 0 && <p className="note">No files here.</p>}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
