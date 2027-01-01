import { useEffect, useState } from 'react';
import { makeReview, rejectSuggestion, said, suggestions, type Named, type Suggestion, type Tasks } from './api';
import { Field } from './Field';
import { Icon } from './Icon';
import { PageBar } from './PageBar';
import { RejectSheet } from './RejectSheet';
import { go } from './route';
import { Select } from './Select';
import { standing } from './Tasks';
import { useMenu } from './useMenu';

/** What Enkidu thinks is worth changing, what was turned down, and the task that looks for more; of one space, or of all. */
export function Suggestions({
  waiting,
  planned,
  spaces,
  spaceId: only,
  wide,
  onMade,
  onRejected,
}: {
  waiting: Suggestion[] | null;
  planned: Tasks | null;
  spaces: Named[];
  spaceId: string | null;
  wide: boolean;
  onMade: () => Promise<void>;
  onRejected: () => Promise<void>;
}) {
  const [shown, setShown] = useState<'waiting' | 'rejected'>('waiting');
  const [rejected, setRejected] = useState<Suggestion[] | null>(null);
  // Whose chats the weekly review reads: those of a space, or those in none.
  const [spaceId, setSpaceId] = useState(only ?? '');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const [rejecting, setRejecting] = useState<Suggestion | null>(null);
  // One that is turned down already only opens.
  const menu = useMenu<Suggestion>('Suggestion', one => [
    { label: 'Open', icon: 'next', press: () => go(`/suggestion/${one.id}`) },
    ...(one.status === 'rejected' ? [] : [{ label: 'Reject', icon: 'cross' as const, bad: true, press: () => setRejecting(one) }]),
  ]);
  const within = spaces.find(one => one.id === only)?.name;
  const all = shown === 'waiting' ? waiting : rejected;
  const listed = only ? all?.filter(one => one.space === within) : all;
  const space = spaces.find(one => one.id === spaceId)?.name ?? '';
  const review = planned?.items.find(
    task => task.name.slice(task.name.indexOf(':') + 1) === 'learning-review' && (task.space ?? '') === space,
  );

  useEffect(() => {
    if (shown === 'rejected') {
      suggestions('rejected').then(setRejected, failure => setProblem(said(failure)));
    }
  }, [shown]);

  async function reject(id: string, note: string) {
    setRejecting(null);
    setProblem('');
    try {
      await rejectSuggestion(id, note);
      await onRejected();
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  async function make() {
    setBusy(true);
    setProblem('');
    try {
      await makeReview(spaceId);
      await onMade();
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  return (
    <>
      <PageBar
        title="Suggestions"
        sub={only ? `in ${within ?? 'a space'}` : waiting ? `${waiting.length} waiting` : undefined}
        backTo={only ? `/space/${only}` : wide ? undefined : '/more'}
      />
      <div className="scroll">
        <div className="narrow">
          <div className="seg">
            <button type="button" aria-pressed={shown === 'waiting'} onClick={() => setShown('waiting')}>
              Waiting
            </button>
            <button type="button" aria-pressed={shown === 'rejected'} onClick={() => setShown('rejected')}>
              Rejected
            </button>
          </div>
          {listed && listed.length > 0 && (
            <div className="list">
              {listed.map(one => (
                <a key={one.id} className="row holdable" href={`#/suggestion/${one.id}`} onContextMenu={menu.hold(one)}>
                  <span>
                    <span className="t">{one.subject}</span>
                    <span className="small">
                      {one.kind} · {one.reason}
                    </span>
                  </span>
                  {one.problem && <span className="tag">cannot apply</span>}
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {listed?.length === 0 && (
            <p className="note">
              {shown === 'waiting'
                ? 'Nothing is waiting. What Enkidu thinks is worth changing in memory, knowledge, skills, agents or spaces is listed here.'
                : 'Nothing was rejected.'}
            </p>
          )}
          <h2 className="group">Weekly review</h2>
          {spaces.length > 0 && !only && (
            <Field label="Chats it reads" id="reads">
              <Select
                id="reads"
                label="Chats it reads"
                value={spaceId}
                options={[{ value: '', title: 'Those in no space' }, ...spaces.map(one => ({ value: one.id, title: `Those of ${one.name}` }))]}
                onChange={setSpaceId}
              />
            </Field>
          )}
          {review ? (
            <div className="list">
              <a className="row" href={`#/task/${review.id}`}>
                <span>
                  <span className="t">{review.name}</span>
                  <span className="small">{standing(review).words}</span>
                </span>
                <Icon name="next" />
              </a>
            </div>
          ) : (
            <button type="button" className="btn" disabled={busy || !planned} onClick={() => void make()}>
              Set up the weekly review
            </button>
          )}
          <p className="note">A task that looks back over your chats once a week and suggests from them. It starts held.</p>
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {rejecting && <RejectSheet onReject={note => void reject(rejecting.id, note)} onClose={() => setRejecting(null)} />}
        </div>
      </div>
    </>
  );
}
