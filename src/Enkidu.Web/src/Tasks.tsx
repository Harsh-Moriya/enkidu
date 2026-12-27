import type { Task, Tasks as Planned } from './api';
import { cost, due, repeats, when } from './names';

const groups: [Task['status'], string][] = [
  ['released', 'Released'],
  ['held', 'Held'],
  ['done', 'Done'],
];

const working = (task: Task) => task.lastRun?.status === 'running' || task.lastRun?.status === 'queued';

export function Tasks({ planned }: { planned: Planned | null }) {
  const released = planned?.items.filter(task => task.status === 'released' && task.nextDue).length ?? 0;
  return (
    <>
      <header className="bar">
        <h1>
          <span className="sub">{planned ? `${released} scheduled` : ' '}</span>
          Tasks
        </h1>
      </header>
      <main className="scroll">
        <div className="narrow">
          {groups.map(([status, label]) => {
            const listed = planned?.items.filter(task => task.status === status) ?? [];
            return (
              listed.length > 0 && (
                <section key={status} className="col" aria-label={label}>
                  <h2 className="group">{label}</h2>
                  <div className="list">
                    {listed.map(task => (
                      <Row key={task.id} task={task} />
                    ))}
                  </div>
                </section>
              )
            );
          })}
          {planned?.items.length === 0 && <p className="note">No tasks yet.</p>}
          {planned?.problems.map(problem => (
            <p key={`${problem.name} ${problem.reason}`} className="note problem">
              {problem.name}: {problem.reason}
            </p>
          ))}
        </div>
      </main>
    </>
  );
}

function Row({ task }: { task: Task }) {
  const run = task.lastRun;
  const waits = task.waitingApprovals > 0;
  const bad = run?.status === 'failed' || run?.status === 'stopped';
  const schedule = [
    task.status === 'held' ? 'not released' : null,
    task.status === 'released' && task.nextDue ? due(task.nextDue) : null,
    task.status === 'released' && task.missed ? 'missed its time' : null,
    task.cron ? repeats(task.cron) : null,
    task.status === 'done' && run?.endedAt ? `done ${when(run.endedAt)}` : null,
  ];
  const state = waits ? 'waiting for your answer' : working(task) ? 'running now' : bad ? `last run ${run.status}` : null;
  const inside = (
    <>
      <span className={waits || bad ? 'dot warn' : working(task) ? 'dot live' : task.status === 'released' ? 'dot ok' : 'dot'} />
      <span>
        <span className="t">{task.name}</span>
        <span className="small">{[...schedule, state].filter(Boolean).join(' · ')}</span>
      </span>
      {run && run.costUsd !== null && <span className="tag">{cost(run.costUsd)}</span>}
    </>
  );
  // What opens is the chat of its latest run, where there is one.
  return run?.conversationId ? (
    <a className="row" href={`#/chat/${run.conversationId}`}>
      {inside}
    </a>
  ) : (
    <div className="row">{inside}</div>
  );
}
