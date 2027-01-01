import { useEffect, useState, type MouseEventHandler } from 'react';
import { chatsOf, type Conversation, type Named, type Space, type Suggestion, type Tasks } from './api';
import { Icon, Lead, type IconName } from './Icon';
import { agentName, when } from './names';
import { PageBar } from './PageBar';
import type { Page } from './pages';
import { go, told } from './route';
import { few, SeeAll } from './SeeAll';
import { shown } from './skills';
import { standing } from './Tasks';
import { useChatMenu } from './useChatMenu';
import { useTaskMenu } from './useTaskMenu';

/** How its own space names an agent: without the space. */
const ownName = (agent: Named) => agentName(agent).slice(agentName(agent).indexOf(':') + 1);

/** One space and what is in it: its chats, tasks, suggestions, changes and agents. */
export function SpacePage({
  space,
  chats,
  planned,
  suggested,
  agents,
  onEdit,
  onUnarchived,
  onChanged,
  onTasksChanged,
}: {
  space: Space | undefined;
  /** Every chat, which says when to read this space's again. */
  chats: Conversation[] | null;
  planned: Tasks | null;
  suggested: Suggestion[] | null;
  agents: Named[];
  onEdit: (id: string, chat: Conversation | null) => void;
  onUnarchived: () => void;
  onChanged: () => void;
  onTasksChanged: () => Promise<void>;
}) {
  const [here, setHere] = useState<Page | null>(null);
  // Said when the space was just made: what its chats may now do.
  const [said] = useState(told);
  const id = space?.id;
  const chatMenu = useChatMenu({
    open: null,
    onEdit: (edited, chat) => {
      onEdit(edited, chat);
      setHere(now => now && { ...now, items: now.items.flatMap(one => (one.id !== edited ? [one] : chat ? [chat] : [])) });
    },
    onUnarchived,
    onChanged,
  });
  const taskMenu = useTaskMenu(onTasksChanged);

  useEffect(() => {
    if (!id) {
      return;
    }

    let wanted = true;
    chatsOf(id, few).then(
      list => wanted && setHere(list),
      () => {},
    );
    return () => {
      wanted = false;
    };
  }, [id, chats]);

  const tasks = planned?.items.filter(task => task.space === space?.name) ?? [];
  const waiting = suggested?.filter(one => one.space === space?.name).length ?? 0;
  const lead = agents.find(agent => (space?.lead ? agent.name === `${space.name}:${space.lead}` || agent.name === space.lead : agent.orchestrator));
  const own = agents.filter(agent => agent.space === space?.name && agent.id !== lead?.id);

  const row = (
    href: string,
    name: string,
    detail: string,
    { tag, icon, onHold }: { tag?: string; icon?: IconName; onHold?: MouseEventHandler<HTMLElement> } = {},
  ) => (
    <a key={href} className={onHold ? 'row holdable' : 'row'} href={href} onContextMenu={onHold}>
      {icon && <Lead icon={icon} />}
      <span>
        <span className="t">{name}</span>
        {detail && <span className="small">{detail}</span>}
      </span>
      {tag && <span className="tag">{tag}</span>}
      <Icon name="next" />
    </a>
  );

  return (
    <>
      <PageBar title={space?.name ?? 'Space'} sub={space?.description} backTo="/spaces" />
      <div className="scroll">
        <div className="narrow">
          {space && (
            <>
              <div className="choices">
                <button type="button" className="btn go" onClick={() => go(`/new?space=${space.id}`)}>
                  New chat here
                </button>
                <button type="button" className="btn" onClick={() => go(`/space/${space.id}/edit`)}>
                  Settings
                </button>
              </div>
              {said && (
                <p className="note said" role="status">
                  {said}
                </p>
              )}
              {chatMenu.problem}
              <section className="col" aria-label="Chats">
                <h2 className="group">Chats</h2>
                {here && here.items.length > 0 ? (
                  <div className="list">
                    {here.items.map(chat =>
                      row(`#/chat/${chat.id}`, chat.title ?? shown(chat.preview ?? 'New chat'), when(chat.updatedAt), { onHold: chatMenu.hold(chat) }),
                    )}
                    {here.next && <SeeAll to={`#/space/${space.id}/chats`}>See all chats</SeeAll>}
                  </div>
                ) : (
                  <p className="note">{here ? 'No chat here yet.' : ' '}</p>
                )}
              </section>
              {tasks.length > 0 && (
                <section className="col" aria-label="Tasks">
                  <h2 className="group">Tasks</h2>
                  <div className="list">
                    {tasks.slice(0, few).map(task => row(`#/task/${task.id}`, task.name, standing(task).words, { onHold: taskMenu.hold(task) }))}
                    {tasks.length > few && <SeeAll to={`#/space/${space.id}/tasks`}>{`See all ${tasks.length} tasks`}</SeeAll>}
                  </div>
                </section>
              )}
              {chatMenu.menu}
              {taskMenu.menu}
              <section className="col" aria-label="Review">
                <h2 className="group">Review</h2>
                <div className="list">
                  {row(`#/suggestions?space=${space.id}`, 'Suggestions', waiting === 0 ? 'nothing waiting' : `${waiting} waiting`, { icon: 'bulb' })}
                  {row(`#/changes?space=${space.id}`, 'Changes', 'what was changed here, and undo', { icon: 'undo' })}
                </div>
              </section>
              <section className="col" aria-label="What it knows and made">
                <h2 className="group">What it knows and made</h2>
                <div className="list">
                  {row(`#/knowledge?space=${space.id}`, 'Knowledge', 'documents its chats can read', { icon: 'book' })}
                  {row(`#/files?where=${space.id}`, 'Files', 'what was made here', { icon: 'folder' })}
                </div>
              </section>
              <section className="col" aria-label="Team">
                <h2 className="group">Team</h2>
                <div className="list">
                  {lead && row(`#/agent/${lead.id}`, ownName(lead), 'answers its chats', { tag: 'lead' })}
                  {own.map(agent => row(`#/agent/${agent.id}`, ownName(agent), agent.description))}
                  {row(`#/skills?space=${space.id}`, 'Skills and tools', 'what a chat here can use', { icon: 'wrench' })}
                </div>
                <button type="button" className="btn" onClick={() => go(`/agents/new?space=${space.name}`)}>
                  New agent here
                </button>
              </section>
            </>
          )}
        </div>
      </div>
    </>
  );
}
