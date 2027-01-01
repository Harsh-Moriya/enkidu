import type { Run } from './api';
import { Icon } from './Icon';
import { cost, when } from './names';

/** A run of a task, which opens its chat. */
export function RunRow({ run }: { run: Run }) {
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
