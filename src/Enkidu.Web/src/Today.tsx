import { useState } from 'react';
import type { Conversation, Pending, Suggestion, Tasks } from './api';
import { Icon } from './Icon';
import { cost, due, momentOf, when } from './names';
import { Offers } from './Offers';
import { Question } from './Question';
import { Sign } from './Sign';
import { few } from './SeeAll';
import { shown } from './skills';
import type { Finished } from './useData';

/** What waits for the user, what is suggested, what runs, what comes next and what was finished today. */
export function Today({
  chats,
  waiting,
  planned,
  finished,
  suggested,
  wide,
  onAnswered,
}: {
  chats: Conversation[] | null;
  waiting: Pending[];
  planned: Tasks | null;
  finished: Finished[];
  suggested: Suggestion[] | null;
  wide: boolean;
  onAnswered: () => void;
}) {
  const [everyRun, setEveryRun] = useState(false);
  const running = chats?.filter(chat => chat.running) ?? [];
  const next = (planned?.items ?? [])
    .filter(task => task.status === 'released' && task.nextDue)
    .sort((one, other) => Date.parse(one.nextDue!) - Date.parse(other.nextDue!))
    .slice(0, few);
  const title = (chat: Conversation) => chat.title ?? shown(chat.preview ?? 'New chat');

  return (
    <>
      <header className="bar">
        <h1>
          <span className="sub">{momentOf()}</span>
          {waiting.length === 0 ? 'All clear' : `${waiting.length} ${waiting.length === 1 ? 'thing' : 'things'} for you`}
        </h1>
        <Sign className="mark" />
      </header>
      <main className="scroll">
        <Offers wide={wide} />
        <div className="cols">
          <section className="col" aria-label="Needs you">
            <h2 className="group wide-only">Needs you</h2>
            {waiting.length === 0 && <p className="card wide-only">Nothing is waiting.</p>}
            {waiting.map(one => {
              const chat = chats?.find(item => item.id === one.conversationId);
              return (
                <Question
                  key={one.approvalId}
                  conversationId={one.conversationId}
                  request={one}
                  from={one.task ?? (chat && title(chat))}
                  until={one.expiresAt && `by ${due(one.expiresAt).replace(/^(today|tonight) /, '')}`}
                  onAnswered={onAnswered}
                  more={
                    <a className="btn" href={`#/chat/${one.conversationId}`}>
                      Open
                    </a>
                  }
                />
              );
            })}
          </section>
          <div className="col">
            {suggested && suggested.length > 0 && (
              <section className="col" aria-label="Suggestions">
                <h2 className="group">Suggestions</h2>
                <div className="list">
                  <a className="row" href="#/suggestions">
                    <span>
                      <span className="t">{suggested.length === 1 ? '1 change is suggested' : `${suggested.length} changes are suggested`}</span>
                      <span className="small">nothing changes until you approve</span>
                    </span>
                    <Icon name="next" />
                  </a>
                </div>
              </section>
            )}
            {running.length > 0 && (
              <section className="col" aria-label="Running now">
                <h2 className="group">Running now</h2>
                <div className="list">
                  {running.map(chat => (
                    <a key={chat.id} className="row" href={`#/chat/${chat.id}`}>
                      <span className="dot live" />
                      <span>
                        <span className="t">{title(chat)}</span>
                        <span className="small">{waiting.some(one => one.conversationId === chat.id) ? 'waiting for you' : 'working'}</span>
                      </span>
                    </a>
                  ))}
                </div>
              </section>
            )}
            <section className="col" aria-label="Next up">
              <h2 className="group">Next up</h2>
              {next.length === 0 ? (
                <p className="note">No task is scheduled.</p>
              ) : (
                <div className="list">
                  {next.map(task => (
                    <a key={task.id} className="row" href={`#/task/${task.id}`}>
                      <span className="dot" />
                      <span>
                        <span className="t">{task.name}</span>
                        <span className="small">{due(task.nextDue!)}</span>
                      </span>
                    </a>
                  ))}
                </div>
              )}
            </section>
          </div>
          <section className="col" aria-label="Finished today">
            <h2 className="group">Finished today</h2>
            {finished.length === 0 ? (
              <p className="note">No task has run yet today.</p>
            ) : (
              <div className="list">
                {[...finished].reverse().slice(0, everyRun ? undefined : few).map(({ task, run }) => {
                  const said = [
                    run.endedAt && when(run.endedAt),
                    run.status === 'completed' ? null : run.status,
                    run.status === 'completed' ? cost(run.costUsd) : run.reason,
                  ]
                    .filter(Boolean)
                    .join(' · ');
                  const inside = (
                    <>
                      <span className={run.status === 'completed' ? 'dot ok' : 'dot warn'} />
                      <span>
                        <span className="t">{task}</span>
                        <span className="small">{said}</span>
                      </span>
                    </>
                  );
                  // A run whose chat was deleted has nothing to open.
                  return run.conversationId ? (
                    <a key={run.id} className="row" href={`#/chat/${run.conversationId}`}>
                      {inside}
                    </a>
                  ) : (
                    <div key={run.id} className="row">
                      {inside}
                    </div>
                  );
                })}
                {finished.length > few && !everyRun && (
                  <button type="button" className="row all" onClick={() => setEveryRun(true)}>
                    <span>{`Show all ${finished.length}`}</span>
                  </button>
                )}
              </div>
            )}
          </section>
        </div>
      </main>
    </>
  );
}
