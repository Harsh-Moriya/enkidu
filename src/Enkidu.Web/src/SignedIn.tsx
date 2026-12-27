import { useEffect, useState } from 'react';
import type { Status } from './api';
import { Chat } from './Chat';
import { ChatList } from './ChatList';
import { Icon } from './Icon';
import { More } from './More';
import { about } from './names';
import { NewChat, NewChatSheet } from './NewChat';
import { useMedia, useRoute, useVisible } from './route';
import { Sign } from './Sign';
import { useData } from './useData';

export function SignedIn({ status, onSignedOut }: { status: Status; onSignedOut: () => void }) {
  const route = useRoute();
  const visible = useVisible();
  // A computer's width holds the list beside the chat; a phone shows one at a time.
  const wide = useMedia('(min-width: 900px)');
  const { chats, waiting, agents, spaces, refresh } = useData(visible);
  const [choosing, setChoosing] = useState(false);

  useEffect(() => {
    if (route.view === 'list') {
      refresh();
    }
  }, [route.view, refresh]);

  const list = (
    <ChatList
      chats={chats}
      waiting={waiting}
      agents={agents}
      spaces={spaces}
      open={route.view === 'chat' ? route.id : null}
      wide={wide}
      onNew={() => setChoosing(true)}
      onAnswered={refresh}
    />
  );
  const more = <More status={status} onSignedOut={onSignedOut} />;
  let screen = null;
  if (route.view === 'chat') {
    const chat = chats?.find(one => one.id === route.id);
    screen = (
      <Chat
        key={route.id}
        id={route.id}
        title={chat?.title ?? null}
        about={chat ? about(chat, agents, spaces) : ''}
        visible={visible}
        onChanged={refresh}
      />
    );
  } else if (route.view === 'new') {
    screen = (
      <NewChat
        key={`${route.agentId} ${route.spaceId}`}
        agentId={route.agentId}
        spaceId={route.spaceId}
        agents={agents}
        spaces={spaces}
        onChanged={refresh}
      />
    );
  }

  const places = (
    <nav className={wide ? 'rail' : 'tabs'} aria-label="Places">
      {wide && <Sign className="mark" />}
      <a href="#/" aria-current={route.view === 'more' ? undefined : 'page'}>
        <span className="pill">
          <Icon name="chat" />
        </span>
        Chats
        {waiting.length > 0 && <span className="count">{waiting.length}</span>}
      </a>
      <a href="#/more" aria-current={route.view === 'more' ? 'page' : undefined}>
        <span className="pill">
          <Icon name="grid" />
        </span>
        More
      </a>
    </nav>
  );

  return (
    <>
      {wide ? (
        <div className="wide-app">
          {places}
          {route.view === 'more' ? (
            <div className="pane">{more}</div>
          ) : (
            <>
              <aside className="listcol">{list}</aside>
              <main className="pane">{screen ?? <p className="center">Choose a chat, or start one.</p>}</main>
            </>
          )}
        </div>
      ) : (
        screen ?? (
          <>
            {route.view === 'more' ? more : list}
            {places}
          </>
        )
      )}
      {choosing && <NewChatSheet spaces={spaces} onClose={() => setChoosing(false)} />}
    </>
  );
}
