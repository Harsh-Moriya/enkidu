import { useEffect, useState, type ReactNode } from 'react';
import { inventory, said, type ServersThere, type SkillsThere, type ToolsThere } from './api';
import { PageBar } from './PageBar';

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
  const [problem, setProblem] = useState('');
  useEffect(() => void inventory(spaceId).then(setRead, failure => setProblem(said(failure))), [spaceId]);

  const given = <T extends { space: string | null }>(items: T[]) => (chatId && !spaceId ? items.filter(one => !one.space) : items);
  const row = (name: string, detail: ReactNode, tag?: string | null, bad?: boolean) => (
    <div key={`${name} ${tag}`} className="row">
      <span>
        <span className="t">{name}</span>
        <span className="small">{detail}</span>
      </span>
      {tag && <span className={bad ? 'tag bad' : 'tag'}>{tag}</span>}
    </div>
  );
  const group = (label: string, rows: ReactNode[], none: string) => (
    <section className="col" aria-label={label}>
      <h2 className="group">{label}</h2>
      {rows.length > 0 ? <div className="list">{rows}</div> : <p className="note">{none}</p>}
    </section>
  );
  const sub = chatId ? 'what this chat can use' : spaceId ? `in ${within ?? 'a space'}` : 'read only';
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
          {read && (
            <>
              {group(
                'Skills',
                given(read[0].items).map(skill => row(`/${skill.name}`, skill.description, skill.space)),
                'No skills.',
              )}
              {group(
                'Your tools',
                given(read[1].items).map(tool =>
                  row(
                    tool.name,
                    [tool.description, tool.space && `in ${tool.space}`, tool.secrets.length > 0 && `given ${tool.secrets.join(', ')}`]
                      .filter(Boolean)
                      .join(' · '),
                    tool.trust,
                    tool.trust === 'changed',
                  ),
                ),
                'No tools of your own.',
              )}
              {group(
                'MCP servers',
                given(read[2].items).map(server =>
                  row(
                    server.name,
                    <>
                      {[server.kind, server.tools !== null && `${server.tools} tools`, server.space && `in ${server.space}`]
                        .filter(Boolean)
                        .join(' · ')}
                      {server.error && <span className="problem"> {server.error}</span>}
                    </>,
                    server.state,
                    server.state === 'failed',
                  ),
                ),
                'No MCP servers connected.',
              )}
              <p className="note">A tool is trusted when you approve its first use in a chat. They are added and changed on the server.</p>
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
