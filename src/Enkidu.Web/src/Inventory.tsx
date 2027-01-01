import { useEffect, useState, type MouseEventHandler, type ReactNode } from 'react';
import { Confirm } from './Confirm';
import { inventory, removeDraft, removeServer, removeTool, said, toolDrafts, type ServersThere, type SkillsThere, type ToolDraftInfo, type ToolsThere } from './api';
import { Icon, Lead, type IconName } from './Icon';
import { PageBar } from './PageBar';
import { confirmed } from './passkey';
import { placeQuery } from './placeQuery';
import { go, told } from './route';
import { useMenu } from './useMenu';

/** A row that can be removed from the list: its screen, and what is said and done to take it away. */
interface Removable {
  name: string;
  to: string;
  /** What opening it is called. */
  open?: string;
  warning: string;
  remove: () => Promise<unknown>;
}

/** The skills, your own tools and the MCP servers: those a chat or a space is given, or all there are. */
export function Inventory({
  spaceId,
  chatId,
  within,
  wide,
}: {
  spaceId: string | null;
  /** The chat this was opened from, which is given only what works everywhere when it is in no space. */
  chatId: string | null;
  within: string | undefined;
  wide: boolean;
}) {
  const [read, setRead] = useState<[SkillsThere, ToolsThere, ServersThere] | null>(null);
  const [drafts, setDrafts] = useState<ToolDraftInfo[]>([]);
  const [done, setDone] = useState(told);
  const [problem, setProblem] = useState('');
  // Counts what was removed from here, after which it is all read again.
  const [removed, setRemoved] = useState(0);
  const [removing, setRemoving] = useState<Removable | null>(null);
  const menu = useMenu<Removable>('Tool or server', one => [
    { label: one.open ?? 'Open', icon: one.open ? 'file' : 'next', press: () => go(one.to) },
    { label: 'Remove', icon: 'bin', bad: true, press: () => setRemoving(one) },
  ]);
  useEffect(() => void inventory(spaceId).then(setRead, failure => setProblem(said(failure))), [spaceId, removed]);
  useEffect(() => {
    if (!chatId && !spaceId) {
      toolDrafts().then(
        found => setDrafts(found.items),
        failure => setProblem(said(failure)),
      );
    }
  }, [chatId, spaceId, removed]);

  const given = <T extends { space: string | null }>(items: T[]) => (chatId && !spaceId ? items.filter(one => !one.space) : items);
  // One that has a screen of its own is a link to it; from a chat, the list is only read.
  const row = (
    icon: IconName,
    key: string,
    name: string,
    detail: ReactNode,
    { tag, bad, to, onHold }: { tag?: string | null; bad?: boolean; to?: string; onHold?: MouseEventHandler<HTMLElement> } = {},
  ) => {
    const inside = (
      <>
        <Lead icon={icon} />
        <span>
          <span className="t">{name}</span>
          <span className="small">{detail}</span>
        </span>
        {tag && <span className={bad ? 'tag bad' : 'tag'}>{tag}</span>}
      </>
    );
    return to && !chatId ? (
      <a key={key} className="row holdable" href={to} onContextMenu={onHold}>
        {inside}
        <Icon name="next" />
      </a>
    ) : (
      <div key={key} className="row">
        {inside}
      </div>
    );
  };
  // On a space's screen, what is added starts out as the space's.
  const add = (to: string, label: string) =>
    !chatId && (
      <button type="button" className="btn" onClick={() => go(`${to}${placeQuery(within ?? null)}`)}>
        {label}
      </button>
    );
  const group = (label: string, rows: ReactNode[], none: string) => (
    <section className="col" aria-label={label}>
      <h2 className="group">{label}</h2>
      {rows.length > 0 ? <div className="list">{rows}</div> : <p className="note">{none}</p>}
    </section>
  );
  const sub = chatId ? 'what this chat can use' : spaceId ? `in ${within ?? 'a space'}` : 'what agents can use';
  const problems = read
    ? [...read[0].problems, ...read[1].problems, ...read[2].problems.map(one => ({ folder: one.source, reason: one.reason }))]
    : [];

  return (
    <>
      <PageBar
        title="Skills and tools"
        sub={sub}
        backTo={chatId ? `/chat/${chatId}` : spaceId ? `/space/${spaceId}` : wide ? undefined : '/more'}
      />
      <div className="scroll">
        <div className="narrow">
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          {read && (
            <>
              {group(
                'Skills',
                given(read[0].items).map(skill => row('bulb', `${skill.name} ${skill.space}`, `/${skill.name}`, skill.description, { tag: skill.space })),
                'No skills.',
              )}
              {group(
                'Your tools',
                given(read[1].items).map(tool => {
                  const to = `#/tool/${tool.name}${placeQuery(tool.space)}`;
                  return row(
                    'wrench',
                    `${tool.name} ${tool.space}`,
                    tool.name,
                    [tool.description, tool.space && `in ${tool.space}`, tool.secrets.length > 0 && `given ${tool.secrets.join(', ')}`]
                      .filter(Boolean)
                      .join(' · '),
                    {
                      tag: tool.update ? 'update ready' : tool.trust,
                      bad: !tool.update && tool.trust === 'changed',
                      to,
                      onHold: menu.hold({
                        name: tool.name,
                        to: to.slice(1),
                        warning: 'It goes to Removed, with the folder Enkidu wrote it in, where you can restore it or delete it for good.',
                        remove: () => confirmed(() => removeTool(tool.name, tool.space)),
                      }),
                    },
                  );
                }),
                'No tools of your own.',
              )}
              {drafts.length > 0 &&
                group(
                  'Written by Enkidu, not installed',
                  drafts.map(draft => {
                    const to = `#/tooldraft?${new URLSearchParams({ folder: draft.folder })}`;
                    return row('wrench', draft.folder, draft.name, draft.problem ?? draft.description, {
                      to,
                      onHold: menu.hold({
                        name: draft.name,
                        to: to.slice(1),
                        open: 'Read it',
                        warning: 'It goes to Removed, where you can restore it or delete it for good.',
                        remove: () => removeDraft(draft.folder),
                      }),
                    });
                  }),
                  '',
                )}
              {add('/tools/new', 'Add a tool')}
              {group(
                'MCP servers',
                given(read[2].items).map(server => {
                  const to = `#/connection/${server.name}${placeQuery(server.space)}`;
                  return row(
                    'plug',
                    `${server.name} ${server.space}`,
                    server.name,
                    <>
                      {[server.kind, server.tools !== null && `${server.tools} tools`, server.space && `in ${server.space}`]
                        .filter(Boolean)
                        .join(' · ')}
                      {server.error && <span className="problem"> {server.error}</span>}
                    </>,
                    {
                      tag: server.state,
                      bad: server.state === 'failed',
                      to,
                      onHold: menu.hold({
                        name: server.name,
                        to: to.slice(1),
                        warning: 'This cannot be undone.',
                        remove: () => confirmed(() => removeServer(server.name, server.space)),
                      }),
                    },
                  );
                }),
                'No MCP servers connected.',
              )}
              {add('/connections/new', 'Add an MCP server')}
              <p className="note">A tool is trusted when you approve its first use in a chat. Skills are changed on the server.</p>
            </>
          )}
          {problems.map(one => (
            <p key={`${one.folder} ${one.reason}`} className="note problem">
              {one.folder}: {one.reason}
            </p>
          ))}
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {removing && (
            <Confirm
              label={`Remove ${removing.name}`}
              question={`Remove ${removing.name}? ${removing.warning}`}
              yes="Remove it"
              action={async () => {
                await removing.remove();
                setDone(`${removing.name} was removed.`);
                setRemoved(count => count + 1);
              }}
              onClose={() => setRemoving(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
