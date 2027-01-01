import type { Space, Task, Tasks } from './api';
import { PageBar } from './PageBar';
import { Grouped, inGroups } from './Tasks';
import { PickHead, SelectButton, useSelection } from './useSelection';
import { useTaskMenu } from './useTaskMenu';

/** Every task of a space, by where each stands. */
export function SpaceTasks({
  id,
  space,
  planned,
  onChanged,
}: {
  id: string;
  space: Space | undefined;
  planned: Tasks | null;
  onChanged: () => Promise<void>;
}) {
  const tasks = planned?.items.filter(task => task.space === space?.name) ?? [];
  const selection = useSelection<Task>(inGroups(tasks), task => task.id);
  const menu = useTaskMenu(onChanged, selection);
  return (
    <>
      {selection.on ? (
        <PickHead count={selection.chosen.length} onAll={selection.all} onStop={selection.stop} />
      ) : (
        <PageBar
          title="Tasks"
          sub={space && `in ${space.name}`}
          backTo={`/space/${id}`}
          action={tasks.length > 0 && <SelectButton onStart={() => selection.start()} />}
        />
      )}
      <div className="scroll">
        <div className="narrow">
          <Grouped tasks={tasks} open={null} selection={selection} onHold={menu.hold} />
          {menu.menu}
        </div>
      </div>
      {menu.picking}
    </>
  );
}
