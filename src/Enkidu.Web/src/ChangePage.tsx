import { useCallback, useEffect, useState } from 'react';
import { changeText, said, undoChange, type LoggedChange, type Named } from './api';
import { Diff } from './Diff';
import { when } from './names';
import { PageBar } from './PageBar';
import { Sheet } from './Sheet';

/** One change: where it came from, what it did to the files, and taking it back. */
export function ChangePage({ id, agents }: { id: string; agents: Named[] }) {
  const [found, setFound] = useState<{ change: LoggedChange; diff: string } | null>(null);
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  const load = useCallback(() => changeText(id).then(setFound, failure => setProblem(said(failure))), [id]);
  useEffect(() => void load(), [load]);

  async function undo() {
    setAsking(false);
    setBusy(true);
    setDone('');
    setProblem('');
    try {
      setDone((await undoChange(id)).message);
      await load();
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  const change = found?.change;
  const by = agents.find(agent => agent.id === change?.agentId)?.name ?? 'Enkidu';
  return (
    <>
      <PageBar title="Change" sub={change && `${change.kind} · ${when(change.createdAt)}`} backTo="/changes" />
      <div className="scroll">
        <div className="narrow">
          {change && (
            <>
              <div className="card">
                <p>
                  <strong>{change.summary}</strong>
                </p>
                {change.conversationId ? (
                  <p>
                    From <a href={`#/chat/${change.conversationId}`}>{change.conversationTitle ?? 'a chat'}</a>, by {by}
                  </p>
                ) : (
                  <p>Made by a command or in the app.</p>
                )}
                {change.space && <p>In the space {change.space}</p>}
                {change.undoesId && (
                  <p>
                    It took back <a href={`#/change/${change.undoesId}`}>an earlier change</a>.
                  </p>
                )}
                {change.undoneAt && <p>Undone {when(change.undoneAt)}.</p>}
              </div>
              <Diff text={found!.diff} />
              {!change.undoneAt && (
                <button type="button" className="btn bad" disabled={busy} onClick={() => setAsking(true)}>
                  Undo this change
                </button>
              )}
            </>
          )}
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
      {asking && (
        <Sheet label="Undo change" onClose={() => setAsking(false)}>
          <p>Take this change back? It works only if the file is still as the change left it.</p>
          <div className="acts">
            <button type="button" className="btn bad" onClick={() => void undo()}>
              Undo
            </button>
            <button type="button" className="btn" onClick={() => setAsking(false)}>
              Keep
            </button>
          </div>
        </Sheet>
      )}
    </>
  );
}
