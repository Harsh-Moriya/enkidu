import { useState, type MouseEventHandler } from 'react';
import { releaseAll, said, type Task, type Tasks as Planned } from './api';
import { Icon } from './Icon';
import { cost, due, repeats, when } from './names';
import { go } from './route';
import { Sheet } from './Sheet';
import { useSelection, PickHead, SelectButton, type Selection } from './useSelection';
import { useTaskMenu } from './useTaskMenu';

const groups: [Task['status'], string][] = [
  ['released', 'Released'],
  ['held', 'Held'],
  ['done', 'Done'],
];

const working = (task: Task) => task.lastRun?.status === 'running' || task.lastRun?.status === 'queued';

export function Tasks({
  planned,
  open,
  wide,
  onChanged,
}: {
  planned: Planned | null;
  open: string | null;
  wide: boolean;
  onChanged: () => Promise<void>;
}) {
  const [asking, setAsking] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  const selection = useSelection<Task>(inGroups(planned?.items ?? []), task => task.id);
  const menu = useTaskMenu(onChanged, selection);
  const select = !!planned?.items.length && <SelectButton onStart={() => selection.start()} />;
  const released = planned?.items.filter(task => task.status === 'released' && task.nextDue).length ?? 0;
  const held = planned?.items.filter(task => task.status === 'held').length ?? 0;

  async function release() {
    setAsking(false);
    setDone('');
    setProblem('');
    try {
      setDone((await releaseAll()).message);
      await onChanged();
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  return (
    <>
      {selection.on ? (
        <PickHead count={selection.chosen.length} onAll={selection.all} onStop={selection.stop} />
      ) : wide ? (
        <div className="top">
          <div className="picks">
            <button type="button" className="btn go" onClick={() => go('/tasks/new')}>
              New task
            </button>
            {select}
          </div>
        </div>
      ) : (
        <header className="bar">
          <h1>
            <span className="sub">{planned ? `${released} scheduled` : ' '}</span>
            Tasks
          </h1>
          {select}
          <button type="button" className="icon" aria-label="New task" onClick={() => go('/tasks/new')}>
            <Icon name="plus" />
          </button>
        </header>
      )}
      <div className="scroll">
        <Grouped tasks={planned?.items ?? []} open={open} selection={selection} onHold={menu.hold} onReleaseAll={() => setAsking(true)} />
        {menu.menu}
        {done && (
          <p className="note said" role="status">
            {done}
          </p>
        )}
        <p className="problem" role="alert">
          {problem}
        </p>
        {planned?.items.length === 0 && <p className="note">No tasks yet.</p>}
        {planned?.problems.map(problem => (
          <p key={`${problem.name} ${problem.reason}`} className="note problem">
            {problem.name}: {problem.reason}
          </p>
        ))}
      </div>
      {menu.picking}
      {asking && (
        <Sheet label="Release all held" onClose={() => setAsking(false)}>
          <p>{`Release ${held === 1 ? 'the held task' : `the ${held} held tasks`}? Those with no time start at once.`}</p>
          <div className="acts">
            <button type="button" className="btn go" onClick={() => void release()}>
              Release
            </button>
            <button type="button" className="btn" onClick={() => setAsking(false)}>
              Not now
            </button>
          </div>
        </Sheet>
      )}
    </>
  );
}

/** Tasks in the order they are listed in: by where they stand. */
export const inGroups = (tasks: Task[]) => groups.flatMap(([status]) => tasks.filter(task => task.status === status));

/** Tasks by where they stand. */
export function Grouped({
  tasks,
  open,
  selection,
  onHold,
  onReleaseAll,
}: {
  tasks: Task[];
  open: string | null;
  selection: Selection<Task>;
  onHold: (task: Task) => MouseEventHandler<HTMLElement>;
  onReleaseAll?: () => void;
}) {
  return groups.map(([status, label]) => {
    const listed = tasks.filter(task => task.status === status);
    return (
      listed.length > 0 && (
        <section key={status} className="col" aria-label={label}>
          <h2 className="group">{label}</h2>
          <div className="list">
            {listed.map(task =>
              selection.on ? (
                selection.row(task, <Inside task={task} />)
              ) : (
                <a
                  key={task.id}
                  className="row holdable"
                  href={`#/task/${task.id}`}
                  aria-current={task.id === open ? 'page' : undefined}
                  onContextMenu={onHold(task)}
                >
                  <Inside task={task} />
                </a>
              ),
            )}
          </div>
          {status === 'held' && onReleaseAll && !selection.on && (
            <button type="button" className="btn" onClick={onReleaseAll}>
              Release all held
            </button>
          )}
        </section>
      )
    );
  });
}

/** Where a task stands, in the dot and the words of its row. */
export function standing(task: Task) {
  const run = task.lastRun;
  const waits = task.waitingApprovals > 0;
  const bad = run?.status === 'failed' || run?.status === 'stopped';
  const words = [
    task.status === 'held' ? 'not released' : null,
    task.status === 'released' && task.nextDue ? due(task.nextDue) : null,
    task.status === 'released' && task.missed ? 'missed its time' : null,
    task.cron ? repeats(task.cron) : null,
    task.status === 'done' && run?.endedAt ? `done ${when(run.endedAt)}` : null,
    waits ? 'waiting for your answer' : working(task) ? 'running now' : bad ? `last run ${run.status}` : null,
  ];
  return {
    dot: waits || bad ? 'dot warn' : working(task) ? 'dot live' : task.status === 'released' ? 'dot ok' : 'dot',
    words: words.filter(Boolean).join(' · '),
  };
}

function Inside({ task }: { task: Task }) {
  const { dot, words } = standing(task);
  const run = task.lastRun;
  return (
    <>
      <span className={dot} />
      <span>
        <span className="t">{task.name}</span>
        <span className="small">{words}</span>
      </span>
      {run && run.costUsd !== null && <span className="tag">{cost(run.costUsd)}</span>}
      <Icon name="next" />
    </>
  );
}
