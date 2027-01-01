import { useState } from 'react';
import { actOnTask, removeTask, said, type Task } from './api';
import { Confirm } from './Confirm';
import { counted, toEach } from './selection';
import { useMenu } from './useMenu';
import { PickActions, type Selection } from './useSelection';

/** What a list of tasks offers for one that is held. */
export function useTaskMenu(onChanged: () => Promise<void>, selection?: Selection<Task>) {
  const [removingThese, setRemovingThese] = useState<Task[] | null>(null);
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

  async function each(tasks: Task[], done: string, action: (task: Task) => Promise<unknown>) {
    setDone('');
    setProblem('');
    const result = await toEach(tasks, task => task.name, action);
    selection!.stop();
    setDone(result.done.length === 0 ? '' : `${done} ${counted(result.done.length, 'task')}.`);
    setProblem(result.problem);
    await onChanged();
  }

  const { hold, menu } = useMenu<Task>('Task', task => [
    { label: 'Run now', icon: 'send', press: () => void act(task, 'run') },
    task.status === 'released'
      ? { label: 'Hold', icon: 'stop', press: () => void act(task, 'hold') }
      : { label: 'Release', icon: 'check', press: () => void act(task, 'release') },
    ...(selection ? [{ label: 'Select', icon: 'list' as const, press: () => selection.start(task) }] : []),
    { label: 'Remove', icon: 'bin', bad: true, press: () => setRemoving(task) },
  ]);

  // Those that already stand where they are being put are passed over.
  const toRelease = selection?.chosen.filter(task => task.status !== 'released') ?? [];
  const toHold = selection?.chosen.filter(task => task.status === 'released') ?? [];

  return {
    hold,
    picking: selection?.on && (
      <PickActions
        count={selection.chosen.length}
        actions={[
          { label: 'Release', icon: 'check', press: () => each(toRelease, 'Released', task => actOnTask(task.name, 'release')) },
          { label: 'Hold', icon: 'stop', press: () => each(toHold, 'Held', task => actOnTask(task.name, 'hold')) },
          { label: 'Remove', icon: 'bin', bad: true, press: () => setRemovingThese(selection.chosen) },
        ]}
      />
    ),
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
        {removingThese && (
          <Confirm
            label="Remove tasks"
            question={`Remove ${counted(removingThese.length, 'task')}? ${removingThese.length === 1 ? 'Its file is' : 'Their files are'} moved to removed/ on the server, and not deleted.`}
            yes="Remove"
            action={() => each(removingThese, 'Removed', task => removeTask(task.name))}
            onClose={() => setRemovingThese(null)}
          />
        )}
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
