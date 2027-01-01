import { useState } from 'react';
import { actOnTask, removeTask, said, type Task } from './api';
import { Confirm } from './Confirm';
import { useMenu } from './useMenu';

/** What a list of tasks offers for one that is held. */
export function useTaskMenu(onChanged: () => Promise<void>) {
  const [removing, setRemoving] = useState<Task | null>(null);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  async function act(task: Task, what: 'run' | 'release' | 'hold') {
    setDone('');
    setProblem('');
    try {
      setDone((await actOnTask(task.name, what)).message);
      await onChanged();
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  const { hold, menu } = useMenu<Task>('Task', task => [
    { label: 'Run now', icon: 'send', press: () => void act(task, 'run') },
    task.status === 'released'
      ? { label: 'Hold', icon: 'stop', press: () => void act(task, 'hold') }
      : { label: 'Release', icon: 'check', press: () => void act(task, 'release') },
    { label: 'Remove', icon: 'bin', bad: true, press: () => setRemoving(task) },
  ]);

  return {
    hold,
    menu: (
      <>
        {done && (
          <p className="note said" role="status">
            {done}
          </p>
        )}
        {problem && (
          <p className="note problem" role="alert">
            {problem}
          </p>
        )}
        {menu}
        {removing && (
          <Confirm
            label="Remove task"
            question={`Remove ${removing.name}? Its file is moved to removed/ on the server, and not deleted.`}
            yes="Remove it"
            action={async () => {
              await removeTask(removing.name);
              await onChanged();
            }}
            onClose={() => setRemoving(null)}
          />
        )}
      </>
    ),
  };
}
