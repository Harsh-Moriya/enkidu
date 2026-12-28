import { useEffect, useState, type FormEvent, type ReactNode } from 'react';
import { actOnTask, changeTask, removeTask, taskRuns, type Run, type Task } from './api';
import { Icon } from './Icon';
import { cost, due, when } from './names';
import { confirmed, saidOfPasskey } from './passkey';
import { back, go, goInstead } from './route';
import { scheduleWords } from './schedule';
import { Sheet } from './Sheet';
import { standing } from './Tasks';

/** One task: what it is, what is done with it and how its runs went. */
export function TaskPage({ task, loaded, onChanged }: { task: Task | undefined; loaded: boolean; onChanged: () => Promise<void> }) {
  const [runs, setRuns] = useState<Run[] | null>(null);
  const [asking, setAsking] = useState<'rename' | 'remove' | null>(null);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  const called = task?.name;
  const newest = `${task?.lastRun?.id} ${task?.lastRun?.status}`;

  // Read again when the newest run changes.
  useEffect(() => {
    if (!called) {
      return;
    }

    let wanted = true;
    taskRuns(called).then(
      list => wanted && setRuns(list),
      () => {},
    );
    return () => {
      wanted = false;
    };
  }, [called, newest]);

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setDone('');
    setProblem('');
    try {
      await action();
      setAsking(null);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  const act = (what: 'release' | 'hold' | 'run') =>
    attempt(async () => {
      setDone((await actOnTask(task!.name, what)).message);
      await onChanged();
    });

  function rename(event: FormEvent) {
    event.preventDefault();
    void attempt(async () => {
      await confirmed(() => changeTask(task!.name, { name: name.trim() }));
      await onChanged();
    });
  }

  const remove = () =>
    attempt(async () => {
      await removeTask(task!.name);
      await onChanged();
      goInstead('/tasks');
    });

  const trouble = (
    <p className="problem" role="alert">
      {problem}
    </p>
  );

  return (
    <>
      <header className="bar chat">
        <button type="button" className="icon back" aria-label="Back" onClick={() => back('/tasks')}>
          <Icon name="back" />
        </button>
        <h1>
          <span className="title">{task?.name ?? 'Task'}</span>
          <span className="sub">{task && standing(task).words}</span>
        </h1>
      </header>
      <div className="scroll">
        <div className="narrow">
          {!task && loaded && <p className="note">There is no such task.</p>}
          {task && (
            <>
              <div className="choices">
                <button type="button" className="btn go" disabled={busy} onClick={() => void act('run')}>
                  Run now
                </button>
                <button type="button" className="btn" disabled={busy} onClick={() => void act(task.status === 'released' ? 'hold' : 'release')}>
                  {task.status === 'released' ? 'Hold' : 'Release'}
                </button>
              </div>
              {done && (
                <p className="note said" role="status">
                  {done}
                </p>
              )}
              {!asking && trouble}
              <Facts task={task} />
              <div className="card">
                <h2>What it is asked</h2>
                <p className="written">{task.prompt}</p>
              </div>
              {runs && runs.length > 0 && (
                <section className="col" aria-label="Runs">
                  <h2 className="group">Runs</h2>
                  <div className="list">
                    {runs.map(run => (
                      <RunRow key={run.id} run={run} />
                    ))}
                  </div>
                </section>
              )}
              <div className="choices">
                <button type="button" className="btn" onClick={() => go(`/task/${task.id}/edit`)}>
                  Edit
                </button>
                <button
                  type="button"
                  className="btn"
                  onClick={() => {
                    setName(task.name.slice(task.name.indexOf(':') + 1));
                    setAsking('rename');
                  }}
                >
                  Rename
                </button>
                <button type="button" className="btn bad" onClick={() => setAsking('remove')}>
                  Remove
                </button>
              </div>
            </>
          )}
        </div>
      </div>
      {task && asking && (
        <Sheet label={asking === 'rename' ? 'Rename task' : 'Remove task'} onClose={() => setAsking(null)}>
          {asking === 'rename' ? (
            <form className="asked" onSubmit={rename}>
              <label className="lbl">
                Name
                <input className="input" autoFocus required autoCapitalize="off" value={name} onChange={event => setName(event.target.value)} />
              </label>
              <button className="btn go" disabled={busy || !name.trim()}>
                Save
              </button>
            </form>
          ) : (
            <>
              <p>Remove {task.name}? Its file is moved to removed/ on the server, and not deleted.</p>
              <div className="acts">
                <button type="button" className="btn bad" disabled={busy} onClick={() => void remove()}>
                  Remove it
                </button>
                <button type="button" className="btn" onClick={() => setAsking(null)}>
                  Keep
                </button>
              </div>
            </>
          )}
          {trouble}
        </Sheet>
      )}
    </>
  );
}

function Facts({ task }: { task: Task }) {
  const timed = task.cron !== null || task.at !== null;
  const facts: [string, ReactNode][] = [
    ['What it is', task.title],
    ['Runs', task.cron ? scheduleWords(task.cron) : task.at ? `once at ${task.at.slice(0, 16).replace('T', ' ')}` : 'when released'],
    ['Next', task.status === 'released' && task.nextDue ? due(task.nextDue) : null],
    ['Time zone', timed ? (task.timeZone ?? "the server's") : null],
    ['Done by', task.runner ? `Claude Code in ${task.folder}` : (task.agent ?? 'the lead chooses')],
    ['Missed runs', task.cron ? (task.catchUp === 'skip' ? 'skipped' : 'run once') : null],
    ['A run may spend', task.capUsd === null ? null : `$${task.capUsd}`],
    ['Waits for you', `${task.holdHours ?? 12} hours`],
  ];
  return (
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
  );
}

function RunRow({ run }: { run: Run }) {
  const files = run.files?.length ?? 0;
  const words = [
    run.reason ? `${run.status}: ${run.reason}` : run.status,
    cost(run.costUsd),
    files > 0 ? `${files} ${files === 1 ? 'file' : 'files'}` : '',
  ];
  const inside = (
    <>
      <span className={run.status === 'completed' ? 'dot ok' : run.status === 'running' || run.status === 'queued' ? 'dot live' : 'dot warn'} />
      <span>
        <span className="t">{when(run.createdAt)}</span>
        <span className="small">{words.filter(Boolean).join(' · ')}</span>
      </span>
    </>
  );
  // What opens is the run's chat, where it still has one.
  return run.conversationId ? (
    <a className="row" href={`#/chat/${run.conversationId}`}>
      {inside}
      <Icon name="next" />
    </a>
  ) : (
    <div className="row">{inside}</div>
  );
}
