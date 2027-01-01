import { useEffect, useState, type ReactNode } from 'react';
import { inventory, said, toolDrafts, type ServersThere, type SkillsThere, type ToolDraftInfo, type ToolsThere } from './api';
import { Icon, Lead, type IconName } from './Icon';
import { PageBar } from './PageBar';
import { placeQuery } from './placeQuery';
import { go, told } from './route';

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
  const [done] = useState(told);
  const [problem, setProblem] = useState('');
  useEffect(() => void inventory(spaceId).then(setRead, failure => setProblem(said(failure))), [spaceId]);
  useEffect(() => {
    if (!chatId && !spaceId) {
      toolDrafts().then(
        found => setDrafts(found.items),
        failure => setProblem(said(failure)),
      );
    }
  }, [chatId, spaceId]);

  const given = <T extends { space: string | null }>(items: T[]) => (chatId && !spaceId ? items.filter(one => !one.space) : items);
  // One that has a screen of its own is a link to it; from a chat, the list is only read.
  const row = (icon: IconName, key: string, name: string, detail: ReactNode, tag?: string | null, bad?: boolean, to?: string) => {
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
      <a key={key} className="row" href={to}>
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
                given(read[0].items).map(skill => row('bulb', `${skill.name} ${skill.space}`, `/${skill.name}`, skill.description, skill.space)),
                'No skills.',
              )}
              {group(
                'Your tools',
                given(read[1].items).map(tool =>
                  row(
                    'wrench',
                    `${tool.name} ${tool.space}`,
                    tool.name,
                    [tool.description, tool.space && `in ${tool.space}`, tool.secrets.length > 0 && `given ${tool.secrets.join(', ')}`]
                      .filter(Boolean)
                      .join(' · '),
                    tool.trust,
                    tool.trust === 'changed',
                    `#/tool/${tool.name}${placeQuery(tool.space)}`,
                  ),
                ),
                'No tools of your own.',
              )}
              {drafts.length > 0 &&
                group(
                  'Written by Enkidu, not installed',
                  drafts.map(draft =>
                    row(
                      'wrench',
                      draft.folder,
                      draft.name,
                      draft.problem ?? draft.description,
                      read[1].items.some(tool => tool.name === draft.name) ? 'differs from yours' : null,
                      false,
                      `#/tooldraft?${new URLSearchParams({ folder: draft.folder })}`,
                    ),
                  ),
                  '',
                )}
              {add('/tools/new', 'Add a tool')}
              {group(
                'MCP servers',
                given(read[2].items).map(server =>
                  row(
                    'plug',
                    `${server.name} ${server.space}`,
                    server.name,
                    <>
                      {[server.kind, server.tools !== null && `${server.tools} tools`, server.space && `in ${server.space}`]
                        .filter(Boolean)
                        .join(' · ')}
                      {server.error && <span className="problem"> {server.error}</span>}
                    </>,
                    server.state,
                    server.state === 'failed',
                    `#/connection/${server.name}${placeQuery(server.space)}`,
                  ),
                ),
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
        </div>
      </div>
    </>
  );
}
