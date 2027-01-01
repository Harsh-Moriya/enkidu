import { useState } from 'react';
import { change, exportUrl, removeChat, said, type Conversation } from './api';
import { ChatMenu } from './ChatMenu';
import { Confirm } from './Confirm';
import { goInstead } from './route';
import { counted, toEach } from './selection';
import { shown } from './skills';
import { useMenu } from './useMenu';
import { PickActions, type Selection } from './useSelection';

/** What a list of chats offers for one that is held. */
export function useChatMenu({
  open,
  onEdit,
  onUnarchived,
  onChanged,
  selection,
  archived = false,
}: {
  /** The chat whose screen is shown, which is left when that chat goes out of the list. */
  open: string | null;
  onEdit: (id: string, chat: Conversation | null) => void;
  onUnarchived: () => void;
  onChanged: () => void;
  /** Where several of the list can be picked. */
  selection?: Selection<Conversation>;
  /** Whether the list is of the archived ones, which are brought back from it. */
  archived?: boolean;
}) {
  const [deleting, setDeleting] = useState<Conversation[] | null>(null);
  // A chat whose new name is asked for, or whether it is to be deleted.
  const [asking, setAsking] = useState<{ chat: Conversation; first: 'rename' | 'delete' } | null>(null);
  const [problem, setProblem] = useState('');

  function gone(chat: Conversation) {
    onEdit(chat.id, null);
    onChanged();
    if (chat.id === open) {
      goInstead('/chats');
    }
  }

  async function shelve(chat: Conversation) {
    setProblem('');
    try {
      await change(chat.id, { archived: !chat.archivedAt });
      if (chat.archivedAt) {
        onEdit(chat.id, null);
        onUnarchived();
        onChanged();
      } else {
        gone(chat);
      }
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  const named = (chat: Conversation) => chat.title ?? shown(chat.preview ?? 'New chat');

  // Takes each from the list as it is done, so that what was left stays on the screen beside why.
  async function each(chats: Conversation[], action: (chat: Conversation) => Promise<unknown>) {
    setProblem('');
    const { done, problem } = await toEach(chats, named, async chat => {
      await action(chat);
      onEdit(chat.id, null);
    });
    selection!.stop();
    setProblem(problem);
    if (archived) {
      onUnarchived();
    }

    onChanged();
    if (done.some(chat => chat.id === open)) {
      goInstead('/chats');
    }
  }

  const { hold, menu } = useMenu<Conversation>('Chat', chat => [
    { label: 'Rename', icon: 'pen', press: () => setAsking({ chat, first: 'rename' }) },
    { label: chat.archivedAt ? 'Unarchive' : 'Archive', icon: 'box', press: () => void shelve(chat) },
    { label: 'Export', icon: 'save', href: exportUrl(chat.id), download: `${chat.title ?? 'chat'}.md` },
    ...(selection ? [{ label: 'Select', icon: 'list' as const, press: () => selection.start(chat) }] : []),
    { label: 'Delete', icon: 'bin', bad: true, press: () => setAsking({ chat, first: 'delete' }) },
  ]);

  return {
    hold,
    problem: problem && (
      <p className="note problem" role="alert">
        {problem}
      </p>
    ),
    picking: selection?.on && (
      <PickActions
        count={selection.chosen.length}
        actions={[
          {
            label: archived ? 'Unarchive' : 'Archive',
            icon: 'box',
            press: () => each(selection.chosen, chat => change(chat.id, { archived: !archived })),
          },
          { label: 'Delete', icon: 'bin', bad: true, press: () => setDeleting(selection.chosen) },
        ]}
      />
    ),
    menu: (
      <>
        {deleting && (
          <Confirm
            label="Delete chats"
            question={`Delete ${counted(deleting.length, 'chat')} and everything in ${deleting.length === 1 ? 'it' : 'them'}? It cannot be undone.`}
            yes="Delete for good"
            action={() => each(deleting, chat => removeChat(chat.id))}
            onClose={() => setDeleting(null)}
          />
        )}
        {menu}
        {asking && (
          <ChatMenu
            chat={asking.chat}
            first={asking.first}
            onClose={() => setAsking(null)}
            onChange={changed => {
              onEdit(changed.id, changed);
              onChanged();
            }}
            onGone={() => gone(asking.chat)}
          />
        )}
      </>
    ),
  };
}
