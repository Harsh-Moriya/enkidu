import { useEffect, useState, type MouseEventHandler, type ReactNode } from 'react';
import { Confirm } from './Confirm';
import { inventory, removeDraft, removeServer, removeTool, said, toolDrafts, type ServersThere, type SkillsThere, type ToolDraftInfo, type ToolsThere } from './api';
import { Icon, Lead, type IconName } from './Icon';
import { PageBar } from './PageBar';
import { confirmed } from './passkey';
import { placeQuery } from './placeQuery';
import { go, told } from './route';
import { counted, toEach } from './selection';
import { useMenu } from './useMenu';
import { PickActions, PickHead, SelectButton, useSelection } from './useSelection';

/** A row that can be removed from the list: its screen, and what is said and done to take it away. */
interface Removable {
  key: string;
  kind: 'tool' | 'server';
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
    // Several servers are not removed at once: their entries are not kept.
    ...(one.kind === 'tool' ? [{ label: 'Select', icon: 'list' as const, press: () => selection.start(one) }] : []),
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
  const ofTool = (tool: ToolsThere['items'][number]): Removable => ({
    key: `tool ${tool.name} ${tool.space}`,
    kind: 'tool',
    name: tool.name,
    to: `/tool/${tool.name}${placeQuery(tool.space)}`,
    warning: 'It goes to Removed, with the folder Enkidu wrote it in, where you can restore it or delete it for good.',
    remove: () => confirmed(() => removeTool(tool.name, tool.space)),
  });
  const ofDraft = (draft: ToolDraftInfo): Removable => ({
    key: `draft ${draft.folder}`,
    kind: 'tool',
    name: draft.name,
    to: `/tooldraft?${new URLSearchParams({ folder: draft.folder })}`,
    open: 'Read it',
    warning: 'It goes to Removed, where you can restore it or delete it for good.',
    remove: () => removeDraft(draft.folder),
  });
  // Those never installed first, as removing an installed tool takes what else was written under its name.
  const tools = read && !chatId ? [...drafts.map(ofDraft), ...given(read[1].items).map(ofTool)] : [];
  const selection = useSelection<Removable>(tools, one => one.key);
  const [removingThese, setRemovingThese] = useState<Removable[] | null>(null);

  async function removeThese(these: Removable[]) {
    setProblem('');
    const result = await toEach(these, one => one.name, one => one.remove());
    selection.stop();
    setDone(result.done.length === 0 ? '' : `Removed ${counted(result.done.length, 'tool')}.`);
    setProblem(result.problem);
    setRemoved(count => count + 1);
  }

  // One that has a screen of its own is a link to it; from a chat, the list is only read.
  const row = (
    icon: IconName,
    key: string,
    name: string,
    detail: ReactNode,
    { tag, bad, to, onHold, pick }: { tag?: string | null; bad?: boolean; to?: string; onHold?: MouseEventHandler<HTMLElement>; pick?: Removable } = {},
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
    if (selection.on && pick) {
      return selection.row(pick, inside);
    }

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
      {selection.on ? (
        <PickHead count={selection.chosen.length} onAll={selection.all} onStop={selection.stop} />
      ) : (
        <PageBar
          title="Skills and tools"
          sub={sub}
          backTo={chatId ? `/chat/${chatId}` : spaceId ? `/space/${spaceId}` : wide ? undefined : '/more'}
          action={tools.length > 0 && <SelectButton onStart={() => selection.start()} />}
        />
      )}
      <div className="scroll">
        <div className="narrow">
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          {read && (
            <>
              {!selection.on &&
                group(
                  'Skills',
                  given(read[0].items).map(skill => row('bulb', `${skill.name} ${skill.space}`, `/${skill.name}`, skill.description, { tag: skill.space })),
                  'No skills.',
                )}
              {group(
                'Your tools',
                given(read[1].items).map(tool => {
                  const one = ofTool(tool);
                  return row(
                    'wrench',
                    `${tool.name} ${tool.space}`,
                    tool.name,
                    [tool.description, tool.space && `in ${tool.space}`, tool.secrets.length > 0 && `given ${tool.secrets.join(', ')}`]
                      .filter(Boolean)
                      .join(' · '),
                    { tag: tool.update ? 'update ready' : tool.trust, bad: !tool.update && tool.trust === 'changed', to: `#${one.to}`, onHold: menu.hold(one), pick: one },
                  );
                }),
                'No tools of your own.',
              )}
              {drafts.length > 0 &&
                group(
                  'Written by Enkidu, not installed',
                  drafts.map(draft => {
                    const one = ofDraft(draft);
                    return row('wrench', draft.folder, draft.name, draft.problem ?? draft.description, { to: `#${one.to}`, onHold: menu.hold(one), pick: one });
                  }),
                  '',
                )}
              {!selection.on && add('/tools/new', 'Add a tool')}
              {!selection.on && group(
                'MCP servers',
                given(read[2].items).map(server => {
                  // One that comes with an account is in no file: it is changed and taken away with the account.
                  const ofAccount = server.kind === 'account';
                  const account = ['outlook', 'outlook-calendar', 'onedrive'].includes(server.name) ? 'Microsoft' : 'Google';
                  const to = ofAccount ? `#/accounts/${account.toLowerCase()}` : `#/connection/${server.name}${placeQuery(server.space)}`;
                  return row(
                    'plug',
                    `${server.name} ${server.space}`,
                    server.name,
                    <>
                      {[ofAccount ? `your ${account} account` : server.kind, server.tools !== null && `${server.tools} tools`, server.space && `in ${server.space}`]
                        .filter(Boolean)
                        .join(' · ')}
                      {server.error && <span className="problem"> {server.error}</span>}
                    </>,
                    {
                      tag: server.state,
                      bad: server.state === 'failed',
                      to,
                      onHold: ofAccount
                        ? undefined
                        : menu.hold({
                            key: `server ${server.name} ${server.space}`,
                            kind: 'server',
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
              {!selection.on && add('/connections/new', 'Add an MCP server')}
              {!selection.on && <p className="note">A tool is trusted when you approve its first use in a chat. Skills are changed on the server.</p>}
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
      {selection.on && (
        <PickActions
          count={selection.chosen.length}
          actions={[{ label: 'Remove', icon: 'bin', bad: true, press: () => setRemovingThese(selection.chosen) }]}
        />
      )}
      {removingThese && (
        <Confirm
          label="Remove tools"
          question={`Remove ${counted(removingThese.length, 'tool')}? ${removingThese.length === 1 ? 'It goes' : 'They go'} to Removed, where you can restore ${removingThese.length === 1 ? 'it' : 'them'} or delete ${removingThese.length === 1 ? 'it' : 'them'} for good.`}
          yes="Remove"
          action={() => removeThese(removingThese)}
          onClose={() => setRemovingThese(null)}
        />
      )}
    </>
  );
}
