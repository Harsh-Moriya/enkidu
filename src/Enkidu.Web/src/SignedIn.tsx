import { useEffect, useState } from 'react';
import type { Status } from './api';
import { ChangePage } from './ChangePage';
import { Changes } from './Changes';
import { Chat } from './Chat';
import { ChatList } from './ChatList';
import { Icon } from './Icon';
import { More } from './More';
import { NewChat, NewChatSheet } from './NewChat';
import { Phone } from './Phone';
import { useMedia, useRoute, useVisible } from './route';
import { Sign } from './Sign';
import { SuggestionPage } from './SuggestionPage';
import { Suggestions } from './Suggestions';
import { TaskForm } from './TaskForm';
import { TaskPage } from './TaskPage';
import { Tasks } from './Tasks';
import { keep } from './push';
import { Today } from './Today';
import { useData } from './useData';

export function SignedIn({ status, onSignedOut }: { status: Status; onSignedOut: () => void }) {
  const route = useRoute();
  const visible = useVisible();
  // A computer's width holds the list beside the chat; a phone shows one at a time.
  const wide = useMedia('(min-width: 900px)');
  const { chats, waiting, planned, finished, suggested, agents, spaces, refresh, reloadTasks, reloadSuggestions } = useData(visible);
  // A failure here is tried again the next time the app is opened.
  useEffect(() => void keep().catch(() => {}), []);
  const [choosing, setChoosing] = useState(false);

  // A screen of lists is read again whenever it is come to.
  useEffect(() => {
    if (route.view !== 'chat' && route.view !== 'new') {
      refresh();
    }
  }, [route.view, refresh]);

  // A list and what is open beside it: the tasks, the places under More, or else the chats.
  const ofTasks = route.view === 'tasks' || route.view === 'task' || route.view === 'taskForm';
  const ofSuggestions = route.view === 'suggestions' || route.view === 'suggestion';
  const ofChanges = route.view === 'changes' || route.view === 'change';
  const ofMore = route.view === 'more' || route.view === 'phone' || ofSuggestions || ofChanges;
  const list = ofMore ? (
    <More status={status} waiting={suggested?.length ?? null} wide={wide} open={route.view === 'phone' ? 'phone' : ofChanges ? 'changes' : 'suggestions'} />
  ) : ofTasks ? (
    <Tasks planned={planned} open={'id' in route ? route.id : null} wide={wide} onChanged={reloadTasks} />
  ) : (
    <ChatList
      chats={chats}
      waiting={waiting}
      agents={agents}
      spaces={spaces}
      open={route.view === 'chat' ? route.id : null}
      wide={wide}
      onNew={() => setChoosing(true)}
    />
  );
  // The screen that stands by itself.
  const place =
    route.view === 'today' ? (
      <Today chats={chats} waiting={waiting} planned={planned} finished={finished} suggested={suggested} wide={wide} onAnswered={refresh} />
    ) : null;
  // A phone's chat has no bar of places to count what waits, so it says so itself for what waits elsewhere.
  const elsewhere = waiting.filter(one => route.view !== 'chat' || one.conversationId !== route.id).length;
  const notice = !wide && elsewhere > 0 && (
    <a className="banner" href="#/">
      {elsewhere === 1 ? '1 thing waits for you' : `${elsewhere} things wait for you`}
    </a>
  );
  let screen = null;
  if (route.view === 'chat') {
    screen = (
      <Chat
        key={route.id}
        id={route.id}
        title={chats?.find(one => one.id === route.id)?.title ?? null}
        agents={agents}
        spaces={spaces}
        visible={visible}
        onChanged={refresh}
        notice={notice}
      />
    );
  } else if (route.view === 'task' || route.view === 'taskForm') {
    const task = planned?.items.find(one => one.id === route.id);
    // The form of a task that is there waits until it has been read.
    screen =
      route.view === 'taskForm' && (task || route.id === null) ? (
        <TaskForm key={route.id ?? 'new'} task={task ?? null} spaces={spaces} onChanged={reloadTasks} />
      ) : (
        <TaskPage key={route.id} task={task} loaded={planned !== null} onChanged={reloadTasks} />
      );
  } else if (route.view === 'phone') {
    screen = <Phone wide={wide} onSignedOut={onSignedOut} />;
  } else if (route.view === 'suggestions' || (route.view === 'more' && wide)) {
    screen = <Suggestions waiting={suggested} planned={planned} spaces={spaces} wide={wide} onMade={reloadTasks} />;
  } else if (route.view === 'suggestion') {
    screen = <SuggestionPage key={route.id} id={route.id} waiting={suggested} onChanged={reloadSuggestions} />;
  } else if (route.view === 'changes') {
    screen = <Changes wide={wide} />;
  } else if (route.view === 'change') {
    screen = <ChangePage key={route.id} id={route.id} agents={agents} />;
  } else if (route.view === 'new') {
    screen = (
      <NewChat
        key={`${route.agentId} ${route.spaceId}`}
        agentId={route.agentId}
        spaceId={route.spaceId}
        agents={agents}
        spaces={spaces}
        onChanged={refresh}
        notice={notice}
      />
    );
  }

  const at = place ? route.view : ofMore ? 'more' : ofTasks ? 'tasks' : 'list';
  const places = (
    <nav className={wide ? 'rail' : 'tabs'} aria-label="Places">
      {wide && <Sign className="mark" />}
      {(
        [
          ['today', '#/', 'home', 'Today'],
          ['list', '#/chats', 'chat', 'Chats'],
          ['tasks', '#/tasks', 'clock', 'Tasks'],
          ['more', '#/more', 'grid', 'More'],
        ] as const
      ).map(([view, href, icon, label]) => (
        <a key={view} href={href} aria-current={at === view ? 'page' : undefined}>
          <span className="pill">
            <Icon name={icon} />
          </span>
          {label}
          {view === 'today' && waiting.length > 0 && <span className="count">{waiting.length}</span>}
        </a>
      ))}
    </nav>
  );

  // A screen of its own is not a main element already, as the others' insides are.
  const Pane = place ? 'div' : 'main';
  return (
    <>
      {/* The same elements at every width, each in its own place, so that turning a phone keeps what was typed and attached. */}
      <div className={wide ? 'wide-app' : 'narrow-app'}>
        {wide && places}
        {!place && (wide || !screen) && <div className="listcol">{list}</div>}
        {(wide || place || screen) && (
          <Pane className="pane">{place ?? screen ?? <p className="center">{ofTasks ? 'Choose a task.' : 'Choose a chat, or start one.'}</p>}</Pane>
        )}
        {!wide && !screen && places}
      </div>
      {choosing && <NewChatSheet spaces={spaces} onClose={() => setChoosing(false)} />}
    </>
  );
}
