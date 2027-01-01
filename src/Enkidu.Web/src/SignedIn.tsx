import { useEffect, useState } from 'react';
import { AgentForm } from './AgentForm';
import { Agents } from './Agents';
import type { Status } from './api';
import { ChangePage } from './ChangePage';
import { Changes } from './Changes';
import { Chat } from './Chat';
import { ChatFiles } from './ChatFiles';
import { ChatList } from './ChatList';
import { DocumentForm } from './DocumentForm';
import { DocumentPage } from './DocumentPage';
import { FilePage } from './FilePage';
import { FileList } from './FileList';
import { Inventory } from './Inventory';
import { Knowledge } from './Knowledge';
import { Memory } from './Memory';
import { MemoryPage } from './MemoryPage';
import { Icon } from './Icon';
import { More } from './More';
import { NewChat, NewChatSheet } from './NewChat';
import { Permissions } from './Permissions';
import { PassphraseAsk } from './PassphraseAsk';
import { Removed } from './Removed';
import { Connection } from './Connection';
import { Tool } from './Tool';
import { ToolDraft } from './ToolDraft';
import { Phone } from './Phone';
import { Server } from './Server';
import { Settings } from './Settings';
import { Usage } from './Usage';
import { ProviderPage } from './ProviderPage';
import { Providers } from './Providers';
import { useMedia, useRoute, useVisible } from './route';
import { Sign } from './Sign';
import { SpaceChats } from './SpaceChats';
import { SpaceForm } from './SpaceForm';
import { SpacePage } from './SpacePage';
import { Spaces } from './Spaces';
import { SpaceTasks } from './SpaceTasks';
import { SuggestionPage } from './SuggestionPage';
import { Suggestions } from './Suggestions';
import { TaskForm } from './TaskForm';
import { TaskPage } from './TaskPage';
import { TaskRuns } from './TaskRuns';
import { Tasks } from './Tasks';
import { keep } from './push';
import { Telegram, TelegramNotify } from './Telegram';
import { Today } from './Today';
import { Vault } from './Vault';
import { Accounts } from './Accounts';
import { GoogleAccountScreen } from './GoogleAccount';
import { MicrosoftAccountScreen } from './MicrosoftAccount';
import { VaultEntryPage } from './VaultEntryPage';
import { VaultForm } from './VaultForm';
import { useData } from './useData';

export function SignedIn({ status, onSignedOut }: { status: Status; onSignedOut: () => void }) {
  const route = useRoute();
  const visible = useVisible();
  // A computer's width holds the list beside the chat; a phone shows one at a time.
  const wide = useMedia('(min-width: 900px)');
  const {
    chats,
    next,
    olderChats,
    editChat,
    forgetChats,
    waiting,
    planned,
    finished,
    suggested,
    agents,
    spaces,
    refresh,
    reloadTasks,
    reloadSuggestions,
    reloadNames,
  } = useData(visible);
  // A failure here is tried again the next time the app is opened.
  useEffect(() => void keep().catch(() => {}), []);
  const [choosing, setChoosing] = useState(false);

  // A screen of lists is read again whenever it is come to.
  useEffect(() => {
    if (route.view !== 'chat' && route.view !== 'new') {
      refresh();
    }
  }, [route.view, refresh]);

  // A list and what is open beside it: the tasks, the spaces, the places under More, or else the chats.
  const ofTasks = route.view === 'tasks' || route.view === 'task' || route.view === 'taskRuns' || route.view === 'taskForm';
  // A space, its settings and what it can use stand under Spaces.
  const spaceOpen =
    route.view === 'space' || route.view === 'spaceChats' || route.view === 'spaceTasks' || route.view === 'spaceForm' ? route.id : route.view === 'skills' && !route.chatId ? route.spaceId : null;
  const ofSpaces = route.view === 'spaces' || route.view === 'spaceForm' || spaceOpen !== null;
  // Which row of More is open; none for the other tabs.
  const under =
    route.view === 'more' || route.view === 'suggestions' || route.view === 'suggestion'
      ? 'suggestions'
      : route.view === 'changes' || route.view === 'change'
        ? 'changes'
        : route.view === 'agents' || route.view === 'agentForm'
          ? 'agents'
          : (route.view === 'skills' && !route.chatId && !route.spaceId) || route.view === 'connection' || route.view === 'tool' || route.view === 'toolDraft'
            ? 'skills'
            : route.view === 'knowledge' || route.view === 'doc' || route.view === 'docForm'
              ? 'knowledge'
              : route.view === 'files' || route.view === 'file'
                ? 'files'
                : route.view === 'memory' || route.view === 'memoryFile'
                  ? 'memory'
                  : route.view === 'removed'
                  ? 'removed'
                  : route.view === 'models' || route.view === 'provider'
                  ? 'models'
                  : route.view === 'accounts' || route.view === 'google' || route.view === 'microsoft'
                    ? 'accounts'
                    : route.view === 'vault' || route.view === 'vaultEntry' || route.view === 'vaultForm'
                    ? 'vault'
                    : route.view === 'telegram' || route.view === 'notify' || route.view === 'usage' || route.view === 'server' || route.view === 'settings' || route.view === 'phone' || route.view === 'permissions'
                      ? route.view
                      : null;
  const ofMore = under !== null;
  const list = under !== null ? (
    <More status={status} waiting={suggested?.length ?? null} wide={wide} open={under} />
  ) : ofSpaces ? (
    <Spaces spaces={spaces} open={spaceOpen} wide={wide} onChanged={reloadNames} />
  ) : ofTasks ? (
    <Tasks planned={planned} open={'id' in route ? route.id : null} wide={wide} onChanged={reloadTasks} />
  ) : (
    <ChatList
      chats={chats}
      next={next}
      older={olderChats}
      onEdit={editChat}
      onUnarchived={forgetChats}
      waiting={waiting}
      agents={agents}
      spaces={spaces}
      open={route.view === 'chat' || route.view === 'chatFiles' ? route.id : route.view === 'skills' ? route.chatId : null}
      wide={wide}
      onNew={() => setChoosing(true)}
      onChanged={refresh}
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
        onEdit={editChat}
        onUnarchived={forgetChats}
        notice={notice}
      />
    );
  } else if (route.view === 'chatFiles') {
    screen = <ChatFiles key={route.id} id={route.id} title={chats?.find(one => one.id === route.id)?.title ?? null} />;
  } else if (route.view === 'task' || route.view === 'taskRuns' || route.view === 'taskForm') {
    const task = planned?.items.find(one => one.id === route.id);
    // The form of a task that is there waits until it has been read.
    screen =
      route.view === 'taskForm' && (task || route.id === null) ? (
        <TaskForm key={route.id ?? 'new'} task={task ?? null} spaces={spaces} onChanged={reloadTasks} />
      ) : route.view === 'taskRuns' && task ? (
        <TaskRuns key={task.id} task={task} />
      ) : (
        <TaskPage key={route.id} task={task} loaded={planned !== null} onChanged={reloadTasks} />
      );
  } else if (route.view === 'phone') {
    screen = <Phone wide={wide} onSignedOut={onSignedOut} />;
  } else if (route.view === 'suggestions' || (route.view === 'more' && wide)) {
    const spaceId = route.view === 'suggestions' ? route.spaceId : null;
    screen = (
      <Suggestions
        key={spaceId}
        waiting={suggested}
        planned={planned}
        spaces={spaces}
        spaceId={spaceId}
        wide={wide}
        onMade={reloadTasks}
        onRejected={reloadSuggestions}
      />
    );
  } else if (route.view === 'suggestion') {
    screen = <SuggestionPage key={route.id} id={route.id} waiting={suggested} onChanged={reloadSuggestions} />;
  } else if (route.view === 'changes') {
    const within = spaces.find(one => one.id === route.spaceId)?.name;
    screen = <Changes key={route.spaceId} spaceId={route.spaceId} within={within} wide={wide} />;
  } else if (route.view === 'change') {
    screen = <ChangePage key={route.id} id={route.id} agents={agents} />;
  } else if (route.view === 'space') {
    const space = spaces.find(one => one.id === route.id);
    screen = (
      <SpacePage
        key={route.id}
        space={space}
        chats={chats}
        planned={planned}
        suggested={suggested}
        agents={agents}
        onEdit={editChat}
        onUnarchived={forgetChats}
        onChanged={refresh}
        onTasksChanged={reloadTasks}
      />
    );
  } else if (route.view === 'spaceChats') {
    screen = (
      <SpaceChats
        key={route.id}
        id={route.id}
        space={spaces.find(one => one.id === route.id)}
        chats={chats}
        onEdit={editChat}
        onUnarchived={forgetChats}
        onChanged={refresh}
      />
    );
  } else if (route.view === 'spaceTasks') {
    screen = (
      <SpaceTasks key={route.id} id={route.id} space={spaces.find(one => one.id === route.id)} planned={planned} onChanged={reloadTasks} />
    );
  } else if (route.view === 'spaceForm') {
    const space = spaces.find(one => one.id === route.id);
    // The settings of a space that is there wait until it has been read.
    screen =
      space || route.id === null ? (
        <SpaceForm key={route.id ?? 'new'} space={space ?? null} agents={agents} onChanged={reloadNames} />
      ) : null;
  } else if (route.view === 'knowledge') {
    screen = (
      <Knowledge key={route.spaceId} spaceId={route.spaceId} spaces={spaces} planned={planned} wide={wide} onMade={reloadTasks} />
    );
  } else if (route.view === 'doc') {
    screen = <DocumentPage key={`${route.spaceId} ${route.path}`} path={route.path} spaceId={route.spaceId} />;
  } else if (route.view === 'docForm') {
    screen = <DocumentForm key={`${route.spaceId} ${route.path}`} path={route.path} spaceId={route.spaceId} />;
  } else if (route.view === 'connection') {
    screen = <Connection key={`${route.name} ${route.space}`} name={route.name} space={route.space} spaces={spaces} />;
  } else if (route.view === 'tool') {
    screen = <Tool key={`${route.name} ${route.space}`} name={route.name} space={route.space} spaces={spaces} />;
  } else if (route.view === 'toolDraft') {
    screen = <ToolDraft key={route.folder} folder={route.folder} spaces={spaces} />;
  } else if (route.view === 'permissions') {
    screen = <Permissions key={route.place} place={route.place} spaces={spaces} agents={agents} wide={wide} />;
  } else if (route.view === 'removed') {
    screen = <Removed wide={wide} />;
  } else if (route.view === 'memory') {
    screen = <Memory wide={wide} />;
  } else if (route.view === 'memoryFile') {
    screen = (
      <MemoryPage
        key={`${route.target} ${route.space} ${route.agent}`}
        target={route.target}
        space={route.space}
        agent={route.agent}
      />
    );
  } else if (route.view === 'files') {
    screen = <FileList key={route.state} state={route.state} where={route.where} spaces={spaces} wide={wide} />;
  } else if (route.view === 'file') {
    screen = <FilePage key={route.id} id={route.id} />;
  } else if (route.view === 'models') {
    screen = <Providers wide={wide} />;
  } else if (route.view === 'provider') {
    screen = <ProviderPage key={route.name} name={route.name} />;
  } else if (route.view === 'accounts') {
    screen = <Accounts wide={wide} />;
  } else if (route.view === 'google') {
    screen = <GoogleAccountScreen />;
  } else if (route.view === 'microsoft') {
    screen = <MicrosoftAccountScreen />;
  } else if (route.view === 'vault') {
    screen = <Vault wide={wide} />;
  } else if (route.view === 'vaultEntry') {
    screen = <VaultEntryPage key={route.name} name={route.name} />;
  } else if (route.view === 'vaultForm') {
    screen = <VaultForm key={route.name} name={route.name} />;
  } else if (route.view === 'telegram') {
    screen = <Telegram wide={wide} />;
  } else if (route.view === 'notify') {
    screen = <TelegramNotify wide={wide} />;
  } else if (route.view === 'usage') {
    screen = <Usage since={route.since} by={route.by} wide={wide} />;
  } else if (route.view === 'settings') {
    screen = <Settings wide={wide} />;
  } else if (route.view === 'server') {
    screen = <Server wide={wide} />;
  } else if (route.view === 'skills') {
    const within = spaces.find(one => one.id === route.spaceId)?.name;
    screen = (
      <Inventory
        key={`${route.spaceId} ${route.chatId}`}
        spaceId={route.spaceId}
        chatId={route.chatId}
        within={within}
        wide={wide}
      />
    );
  } else if (route.view === 'agents') {
    screen = <Agents wide={wide} onChanged={reloadNames} />;
  } else if (route.view === 'agentForm') {
    const agent = agents.find(one => one.id === route.id);
    screen =
      agent || route.id === null ? (
        <AgentForm key={route.id ?? 'new'} agent={agent ?? null} within={route.space} spaces={spaces} onChanged={reloadNames} />
      ) : null;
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

  const at = place ? route.view : ofSpaces ? 'spaces' : ofMore ? 'more' : ofTasks ? 'tasks' : 'list';
  const places = (
    <nav className={wide ? 'rail' : 'tabs'} aria-label="Places">
      {wide && <Sign className="mark" />}
      {(
        [
          ['today', '#/', 'home', 'Today'],
          ['list', '#/chats', 'chat', 'Chats'],
          ['tasks', '#/tasks', 'clock', 'Tasks'],
          ['spaces', '#/spaces', 'layers', 'Spaces'],
          ['more', '#/more', 'grid', 'More'],
        ] as const
      ).map(([view, href, icon, label]) => {
        const count = view === 'today' ? waiting.length : 0;
        return (
          // A phone's bar has no room for names, so each is said to what reads the screen.
          <a
            key={view}
            href={href}
            aria-current={at === view ? 'page' : undefined}
            aria-label={wide ? undefined : count ? `${label}, ${count} waiting` : label}
          >
            {wide ? (
              <>
                <span className="pill">
                  <Icon name={icon} />
                </span>
                {label}
              </>
            ) : (
              <Icon name={icon} />
            )}
            {count > 0 && <span className="count">{count}</span>}
          </a>
        );
      })}
    </nav>
  );

  // A screen of its own is not a main element already, as the others' insides are.
  const Pane = place ? 'div' : 'main';
  return (
    <>
      {/* The same elements at every width, each in its own place, so that turning a phone keeps what was typed and attached. */}
      <PassphraseAsk />
      <div className={wide ? 'wide-app' : 'narrow-app'}>
        {wide && places}
        {!place && (wide || !screen) && <div className="listcol">{list}</div>}
        {(wide || place || screen) && (
          <Pane className="pane">{place ?? screen ?? (
            <p className="center">{ofTasks ? 'Choose a task.' : ofSpaces ? 'Choose a space, or make one.' : 'Choose a chat, or start one.'}</p>
          )}</Pane>
        )}
        {!wide && !screen && places}
      </div>
      {choosing && <NewChatSheet spaces={spaces} onClose={() => setChoosing(false)} />}
    </>
  );
}
