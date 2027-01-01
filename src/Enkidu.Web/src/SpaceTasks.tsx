import type { Space, Tasks } from './api';
import { PageBar } from './PageBar';
import { Grouped } from './Tasks';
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
  const menu = useTaskMenu(onChanged);
  return (
    <>
      <PageBar title="Tasks" sub={space && `in ${space.name}`} backTo={`/space/${id}`} />
      <div className="scroll">
        <div className="narrow">
          <Grouped tasks={planned?.items.filter(task => task.space === space?.name) ?? []} open={null} onHold={menu.hold} />
          {menu.menu}
        </div>
      </div>
    </>
  );
}
