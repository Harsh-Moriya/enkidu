import { useEffect, useState } from 'react';
import { Confirm } from './Confirm';
import { knowledge, said, setUpLibrarian, writeDocument, type Doc, type Knowledge as Listed, type Named, type Tasks } from './api';
import { Icon } from './Icon';
import { dayOf } from './names';
import { PageBar } from './PageBar';
import { go, goInstead, told } from './route';
import { standing } from './Tasks';
import { useMenu } from './useMenu';

/** The documents agents can read, of one space or those in none. */
export function Knowledge({
  spaceId,
  spaces,
  planned,
  wide,
  onMade,
}: {
  spaceId: string | null;
  spaces: Named[];
  planned: Tasks | null;
  wide: boolean;
  onMade: () => Promise<void>;
}) {
  const [listed, setListed] = useState<Listed | null>(null);
  const [done, setDone] = useState(told);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  // Counts what was removed from here, after which the list is read again.
  const [removed, setRemoved] = useState(0);
  const [removing, setRemoving] = useState<Doc | null>(null);
  useEffect(() => void knowledge(spaceId).then(setListed, failure => setProblem(said(failure))), [spaceId, removed]);
  const addressOf = (one: Doc) => `/doc?path=${encodeURIComponent(one.path)}${spaceId ? `&space=${spaceId}` : ''}`;
  const menu = useMenu<Doc>('Document', one => [
    { label: 'Open', icon: 'next', press: () => go(addressOf(one)) },
    { label: 'Remove', icon: 'bin', bad: true, press: () => setRemoving(one) },
  ]);

  const inSpace = spaceId ? `?space=${spaceId}` : '';
  const space = spaces.find(one => one.id === spaceId)?.name ?? '';
  // A space is given what works everywhere as well, which is changed where it is listed.
  const documents = listed?.items.filter(one => !spaceId || one.space !== null);
  const librarian = planned?.items.find(
    task => task.name.slice(task.name.indexOf(':') + 1) === 'knowledge-librarian' && (task.space ?? '') === space,
  );

  async function setUp() {
    setBusy(true);
    setProblem('');
    try {
      await setUpLibrarian(spaceId);
      await onMade();
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  return (
    <>
      <PageBar
        title="Knowledge"
        sub={documents ? `${documents.length} ${documents.length === 1 ? 'document' : 'documents'}` : undefined}
        backTo={spaceId ? `/space/${spaceId}` : wide ? undefined : '/more'}
      />
      <div className="scroll">
        <div className="narrow">
          {spaces.length > 0 && (
            <div className="chips">
              {[{ id: null, name: 'No space' }, ...spaces].map(one => (
                <button
                  key={one.name}
                  type="button"
                  aria-pressed={one.id === spaceId}
                  onClick={() => goInstead(one.id ? `/knowledge?space=${one.id}` : '/knowledge')}
                >
                  {one.name}
                </button>
              ))}
            </div>
          )}
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          <button type="button" className="btn go" onClick={() => go(`/docform${inSpace}`)}>
            New document
          </button>
          {documents && documents.length > 0 && (
            <div className="list">
              {documents.map(one => (
                <a key={one.path} className="row holdable" href={`#${addressOf(one)}`} onContextMenu={menu.hold(one)}>
                  <span>
                    <span className="t">{one.path}.md</span>
                    <span className="small">{[one.description, dayOf(one.updated)].filter(Boolean).join(' · ')}</span>
                  </span>
                  {one.oversized && <span className="tag">long</span>}
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {documents?.length === 0 && <p className="note">No documents yet. What is written here, agents can read when it matters.</p>}
          {spaceId && <p className="note">Chats here also read the documents in no space.</p>}
          {listed?.problems.map(one => (
            <p key={`${one.path} ${one.reason}`} className="note problem">
              {one.path}: {one.reason}
            </p>
          ))}
          <h2 className="group">Librarian</h2>
          {librarian ? (
            <div className="list">
              <a className="row" href={`#/task/${librarian.id}`}>
                <span>
                  <span className="t">{librarian.name}</span>
                  <span className="small">{standing(librarian).words}</span>
                </span>
                <Icon name="next" />
              </a>
            </div>
          ) : (
            <button type="button" className="btn" disabled={busy} onClick={() => void setUp()}>
              Set up the librarian
            </button>
          )}
          <p className="note">A weekly task that tidies these documents and asks you about every change.</p>
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {removing && (
            <Confirm
              label="Remove document"
              question={`Remove ${removing.path}.md? It moves into removed/ on the server, where it is kept and no longer read.`}
              yes="Remove it"
              action={async () => {
                setDone((await writeDocument('DELETE', removing.path, spaceId)).message);
                setRemoved(count => count + 1);
              }}
              onClose={() => setRemoving(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
