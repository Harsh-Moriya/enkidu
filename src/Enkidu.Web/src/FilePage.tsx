import { useEffect, useState, type ReactNode } from 'react';
import { fileOf, said, type AgentFile } from './api';
import { FileAsk } from './FileAsk';
import { FileCard } from './FileCard';
import { when } from './names';
import { PageBar } from './PageBar';

/** One file: what is known about it, saving or sharing it, and changing or removing it. */
export function FilePage({ id }: { id: string }) {
  const [file, setFile] = useState<AgentFile | null>(null);
  const [asking, setAsking] = useState<'move' | 'describe' | 'remove' | null>(null);
  const [problem, setProblem] = useState('');
  useEffect(() => void fileOf(id).then(setFile, failure => setProblem(said(failure))), [id]);

  const facts: [string, ReactNode][] = file
    ? [
        ['Holds', file.description],
        ['From', file.conversationId && <a href={`#/chat/${file.conversationId}`}>{file.conversationTitle ?? 'a chat'}</a>],
        ['Task', file.task],
        ['Folder', file.path.slice(0, file.path.lastIndexOf('/'))],
        ['Changed', when(file.updatedAt)],
      ]
    : [];
  const present = file?.state === 'present';

  return (
    <>
      <PageBar title={file?.name ?? 'File'} sub={file && !present ? file.state : undefined} backTo="/files" />
      <div className="scroll">
        <div className="narrow">
          {file && (
            <>
              <dl className="card facts">
                {facts.map(
                  ([label, value]) =>
                    value && (
                      <div key={label}>
                        <dt>{label}</dt>
                        <dd>{value}</dd>
                      </div>
                    ),
                )}
              </dl>
              {/* Keyed by the name, so that what failed for the old one is not said of the new. */}
              {present && <FileCard key={file.name} url={`/v1/files/${file.id}/content`} name={file.name} size={file.sizeBytes} />}
              {file.state !== 'removed' && (
                <div className="choices">
                  {present && (
                    <button type="button" className="btn" onClick={() => setAsking('move')}>
                      Rename or move
                    </button>
                  )}
                  <button type="button" className="btn" onClick={() => setAsking('describe')}>
                    Describe
                  </button>
                  <button type="button" className="btn bad" onClick={() => setAsking('remove')}>
                    Remove
                  </button>
                </div>
              )}
            </>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          {asking && file && <FileAsk file={file} what={asking} onDone={setFile} onClose={() => setAsking(null)} />}
        </div>
      </div>
    </>
  );
}
