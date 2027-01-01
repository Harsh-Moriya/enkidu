import type { Space, Tasks } from './api';
import { PageBar } from './PageBar';
import { Grouped } from './Tasks';

/** Every task of a space, by where each stands. */
export function SpaceTasks({ id, space, planned }: { id: string; space: Space | undefined; planned: Tasks | null }) {
  return (
    <>
      <PageBar title="Tasks" sub={space && `in ${space.name}`} backTo={`/space/${id}`} />
      <div className="scroll">
        <div className="narrow">
          <Grouped tasks={planned?.items.filter(task => task.space === space?.name) ?? []} open={null} />
        </div>
      </div>
    </>
  );
}
