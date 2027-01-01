import { taskRuns, type Task } from './api';
import { Older } from './Older';
import { PageBar } from './PageBar';
import { RunRow } from './RunRow';
import { usePages } from './usePages';

/** Every run of a task, newest first. */
export function TaskRuns({ task }: { task: Task }) {
  const { items, next, more, problem } = usePages(
    task.name,
    before => taskRuns(task.name, before),
    `${task.lastRun?.id} ${task.lastRun?.status}`,
  );

  return (
    <>
      <PageBar title="Runs" sub={task.name} backTo={`/task/${task.id}`} />
      <div className="scroll">
        <div className="narrow">
          {items && items.length > 0 && (
            <div className="list">
              {items.map(run => (
                <RunRow key={run.id} run={run} />
              ))}
            </div>
          )}
          {next && (
            <Older after={next} read={more}>
              Loading older runs…
            </Older>
          )}
          {items?.length === 0 && <p className="note">It has not run yet.</p>}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
