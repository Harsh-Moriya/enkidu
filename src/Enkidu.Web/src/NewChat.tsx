import { useEffect, useRef, useState, type ReactNode } from 'react';
import { agents as readAgents, change, create, type Change, type Named } from './api';
import { sendWith } from './attach';
import { Composer } from './Composer';
import { Icon } from './Icon';
import { ModelChoice } from './ModelChoice';
import { ModelSheet } from './ModelSheet';
import { about, agentName } from './names';
import { back, go, goInstead } from './route';
import { Sheet } from './Sheet';

/** Asks who the next chat is with and where. */
export function NewChatSheet({ spaces, onClose }: { spaces: Named[]; onClose: () => void }) {
  const [spaceId, setSpaceId] = useState<string | null>(null);
  const [agentId, setAgentId] = useState<string | null>(null);
  const [agents, setAgents] = useState<Named[]>([]);

  useEffect(() => {
    let current = true;
    readAgents(spaceId).then(
      items => current && setAgents(spaceId ? items : items.filter(agent => !agent.space)),
      () => {},
    );
    return () => {
      current = false;
    };
  }, [spaceId]);

  function start() {
    const chosen = new URLSearchParams();
    if (agentId) {
      chosen.set('agent', agentId);
    }

    if (spaceId) {
      chosen.set('space', spaceId);
    }

    onClose();
    go(`/new?${chosen}`);
  }

  const choice = (name: string, detail: string, chosen: boolean, choose: () => void) => (
    <button key={name} type="button" className="row" aria-pressed={chosen} onClick={choose}>
      <span className={chosen ? 'dot ok' : 'dot'} />
      <span>
        <span className="t">{name}</span>
        {detail && <span className="small">{detail}</span>}
      </span>
    </button>
  );

  return (
    <Sheet label="New chat" onClose={onClose}>
      <h2 className="group">New chat with</h2>
      <div className="list">
        {agents.map(agent =>
          choice(agentName(agent), agent.description, agentId ? agent.id === agentId : !spaceId && !!agent.orchestrator, () => setAgentId(agent.id)),
        )}
      </div>
      <h2 className="group">In</h2>
      <div className="list">
        {[{ id: null, name: 'No space' }, ...spaces].map(space =>
          choice(space.name, '', space.id === spaceId, () => {
            setSpaceId(space.id);
            setAgentId(null);
          }),
        )}
      </div>
      <button type="button" className="btn go" onClick={start}>
        Start chat
      </button>
    </Sheet>
  );
}

/** A chat nothing has been said in. It is made when the first message is sent. */
export function NewChat({
  agentId,
  spaceId,
  agents,
  spaces,
  onChanged,
  notice,
}: {
  agentId: string | null;
  spaceId: string | null;
  agents: Named[];
  spaces: Named[];
  onChanged: () => void;
  notice: ReactNode;
}) {
  // A message that could not be sent is tried again in the same chat.
  const made = useRef<string | null>(null);
  // Chosen before there is a chat to hold it, so given to the chat once it is made.
  const [chosen, setChosen] = useState<Change>({});
  const [choosing, setChoosing] = useState(false);
  const usual = agents.find(agent => (agentId ? agent.id === agentId : !spaceId && agent.orchestrator))?.model ?? null;

  async function post(text: string, files: File[], imageModel?: string) {
    made.current ??= (await create(spaceId, agentId)).id;
    if (chosen.model || chosen.reasoning) {
      await change(made.current, chosen);
    }

    await sendWith(made.current, text, files, imageModel);
    onChanged();
    goInstead(`/chat/${made.current}`);
  }

  return (
    <>
      <header className="bar chat">
        <button type="button" className="icon back" aria-label="Back" onClick={() => back()}>
          <Icon name="back" />
        </button>
        <h1>
          New chat
          <span className="sub">{about({ agentId, spaceId }, agents, spaces)}</span>
        </h1>
      </header>
      {notice}
      <div className="scroll" />
      {choosing && (
        <ModelSheet
          model={chosen.model || null}
          reasoning={chosen.reasoning || null}
          fallback={usual}
          // Another model is asked for without the level chosen for the one before, as the service does.
          onChoose={async asked => setChosen(now => (asked.model === undefined ? { ...now, ...asked } : asked))}
          onClose={() => setChoosing(false)}
        />
      )}
      <Composer
        spaceId={spaceId}
        onSend={post}
        holds
        model={<ModelChoice model={chosen.model || usual} reasoning={chosen.reasoning || null} onClick={() => setChoosing(true)} />}
      />
    </>
  );
}
